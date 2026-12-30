using MeetingAssist.Core.Assistant;
using MeetingAssist.Core.Audio;
using MeetingAssist.Core.Profiles;
using MeetingAssist.Core.Transcription;
using static MeetingAssist.Tests.Doubles;

namespace MeetingAssist.Tests;

/// <summary>
/// An Ask when the model is overloaded, silent or slow. It had no time limit, no second model and
/// one retry for an empty answer only, so a busy moment at Google was a blank panel or an error.
/// </summary>
public class AnswerRecoveryTests
{
    private static readonly Turn Fails = new([], new InvalidOperationException("overloaded"));
    private static readonly Turn Hangs = new([], HangsAfter: true);

    private static CueAssistant Build(IAnswerModel primary, IAnswerModel? backup = null) =>
        new(new ResilientAnswerModel(primary, backup)
        {
            FirstTextTimeout = TimeSpan.FromMilliseconds(150),
            StallTimeout = TimeSpan.FromMilliseconds(150)
        });

    private static Task<string> Ask(CueAssistant assistant) => Collect(assistant.AskAsync(
        new AssistRequest(ContextProfile.Sample(), [], [
            new TranscriptSegment(Guid.NewGuid(), AudioChannelKind.Loopback, TimeSpan.Zero, TimeSpan.FromSeconds(2),
                "What does it cost?", SegmentCutReason.Silence)
        ]), default)).WaitAsync(TimeSpan.FromSeconds(5));

    [Fact]
    public async Task A_working_model_is_the_only_one_asked()
    {
        var backup = new ScriptedModel("small", new Turn(["- backup"]));
        using var assistant = Build(new ScriptedModel("big", new Turn(["- a", "nswer"])), backup);

        Assert.Equal("- answer", await Ask(assistant));
        Assert.Empty(backup.Prompts);
    }

    public static TheoryData<string> Troubles => ["fails", "hangs", "empty"];

    [Theory]
    [MemberData(nameof(Troubles))]
    public async Task A_model_that_does_not_answer_is_replaced_by_the_backup_and_the_notes_say_so(string trouble)
    {
        var turn = trouble switch { "fails" => Fails, "hangs" => Hangs, _ => new Turn([]) };
        using var assistant = Build(new ScriptedModel("big", turn), new ScriptedModel("small", new Turn(["- answer"])));

        Assert.Equal("- Note: answered by the backup model (small); check any figures\n- answer", await Ask(assistant));
    }

    [Fact]
    public async Task Without_a_backup_the_same_model_gets_a_second_chance()
    {
        using var assistant = Build(new ScriptedModel("big", Fails, new Turn(["- answer"])));

        Assert.Equal("- answer", await Ask(assistant));
    }

    [Fact]
    public async Task When_nothing_answers_the_overlay_says_why()
    {
        using var failing = Build(new ScriptedModel("big", Fails), new ScriptedModel("small", Fails));
        Assert.Equal("- No answer: small is overloaded. Press Ask again", await Ask(failing));

        using var hanging = Build(new ScriptedModel("big", Hangs), new ScriptedModel("small", Hangs));
        Assert.Equal("- No answer: small did not answer in time. Press Ask again", await Ask(hanging));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_that_breaks_off_is_kept_and_marked(bool hangs)
    {
        var turn = hangs ? new Turn(["- half"], HangsAfter: true) : new Turn(["- half"], new IOException("reset"));
        var backup = new ScriptedModel("small", new Turn(["- other"]));
        using var assistant = Build(new ScriptedModel("big", turn), backup);

        Assert.Equal("- half\n- (cut short; press Ask again for the rest)", await Ask(assistant));
        Assert.Empty(backup.Prompts);
    }

    [Fact]
    public async Task Cancelling_an_Ask_is_not_taken_for_a_failure()
    {
        var backup = new ScriptedModel("small", new Turn(["- backup"]));
        var model = new ResilientAnswerModel(new ScriptedModel("big", Hangs), backup);
        using var cts = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Collect(model.CompleteAsync("s", "u", 0, cts.Token)).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(backup.Prompts);
    }
}
