using System.Runtime.CompilerServices;
using Xunit;

namespace TaktaBatyr.Tests.Samples;

using TaktaBatyr.Samples.PullRequestReview;

public sealed class PullRequestReviewTests
{
    private static readonly ReviewChecklist Rules = new(
    [
        new ReviewRule("Console.WriteLine", "Пишите в лог через ILogger."),
        new ReviewRule("catch { }", "Не глотайте исключения молча."),
    ]);

    [Fact]
    public async Task Reviewer_WaitsForCi_ThenCommentsAndRequestsChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var room = new PullRequestReviewRoom(new RuleReviewMind(), Rules);
        await using var log = new EventLog<Reviewer>(room.Desk, ct);

        room.Pushed(Push("a1", Changed("Program.cs", "var x = 1;", "Console.WriteLine(x);")));
        room.CiFinished("a1", CiOutcome.Passed);

        var posted = await ReadUntilVerdictAsync(room, ct);
        var events = await log.UntilAsync(e => e is ThinkingCompleted<Reviewer>);

        // Думал один раз — когда сборка этого коммита прошла
        var started = Assert.Single(events.OfType<ThinkingStarted<Reviewer>>());
        Assert.Equal(new CiResult("a1", CiOutcome.Passed), started.Basis.Get<CiResult>());

        var comment = Assert.IsType<ReviewComment>(posted[0].Step);
        Assert.Equal(("Program.cs", 2), (comment.Path, comment.Line));

        var verdict = Assert.IsType<ReviewVerdict>(posted[^1].Step);
        Assert.Equal(VerdictKind.RequestChanges, verdict.Kind);
        Assert.All(posted, post => Assert.Equal("a1", post.HeadSha));
    }

    [Fact]
    public async Task Reviewer_CiFailed_AsksToFixBuild_WithoutLineComments()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var room = new PullRequestReviewRoom(new RuleReviewMind(), Rules);

        room.Pushed(Push("b1", Changed("Program.cs", "Console.WriteLine(1);")));
        room.CiFinished("b1", CiOutcome.Failed);

        var posted = await ReadUntilVerdictAsync(room, ct);

        var verdict = Assert.IsType<ReviewVerdict>(Assert.Single(posted).Step);
        Assert.Equal("Сначала почините сборку.", verdict.Summary);
    }

    [Fact]
    public async Task NewPush_DuringReview_FinishesFile_AndReviewsNewCommit()
    {
        var ct = TestContext.Current.CancellationToken;
        var mind = new GatedMind();
        await using var room = new PullRequestReviewRoom(mind, Rules);
        await using var log = new EventLog<Reviewer>(room.Desk, ct);

        room.Pushed(Push(
            "c1",
            Changed("A.cs", "Console.WriteLine(1);"),
            Changed("B.cs", "Console.WriteLine(2);")));
        room.CiFinished("c1", CiOutcome.Passed);
        await mind.FirstStarted.WaitAsync(ct);

        // Пока ревьюер смотрит A.cs, пришёл новый коммит
        room.Pushed(Push("c2", Changed("A.cs", "logger.LogInformation(\"1\");")));
        await log.UntilAsync(e => e is ThinkingSuperseded<Reviewer>);
        room.CiFinished("c2", CiOutcome.Passed);
        mind.Release();

        var posted = await ReadUntilVerdictAsync(room, ct);

        // Старому коммиту: A.cs досмотрен, B.cs и вердикта нет
        var old = Assert.Single(posted, post => post.HeadSha == "c1");
        Assert.Equal("A.cs", Assert.IsType<ReviewComment>(old.Step).Path);

        // Новому — свой вердикт
        Assert.Equal("c2", posted[^1].HeadSha);
        Assert.Equal(VerdictKind.Approve, Assert.IsType<ReviewVerdict>(posted[^1].Step).Kind);
    }

    private static PullRequest Push(string headSha, params ChangedFile[] files)
    {
        return new PullRequest(7, headSha, files);
    }

    private static ChangedFile Changed(string path, params string[] addedLines)
    {
        return new ChangedFile(path, addedLines);
    }

    private static async Task<IReadOnlyList<Posted>> ReadUntilVerdictAsync(
        PullRequestReviewRoom room,
        CancellationToken ct)
    {
        var posted = new List<Posted>();
        Posted next;

        do
        {
            next = await room.Thread.ReadAsync(ct);
            posted.Add(next);
        }
        while (next.Step is not ReviewVerdict);

        return posted;
    }

    // Первый файл — ждёт разрешения; дальше — по правилам
    private sealed class GatedMind : IReviewMind
    {
        private readonly RuleReviewMind _inner = new();

        private readonly TaskCompletionSource _firstStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _gate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _calls;

        public Task FirstStarted => _firstStarted.Task;

        public void Release()
        {
            _gate.SetResult();
        }

        public async IAsyncEnumerable<ReviewComment> InspectAsync(
            ChangedFile file,
            ReviewChecklist checklist,
            [EnumeratorCancellation] CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                _firstStarted.SetResult();
                await _gate.Task.WaitAsync(ct);
            }

            await foreach (var comment in _inner.InspectAsync(file, checklist, ct))
            {
                yield return comment;
            }
        }
    }
}
