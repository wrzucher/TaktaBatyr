using System.Threading.Channels;

namespace TaktaBatyr.Samples.PullRequestReview;

/// <summary>Что ушло в GitHub: решение ревьюера и коммит, к которому оно.</summary>
public sealed record Posted(
    string HeadSha,
    ReviewStep Step);

/// <summary>Ревью одного PR: стол, ревьюер и доставка решений в GitHub.</summary>
public sealed class PullRequestReviewRoom : IAsyncDisposable
{
    private readonly LiveDesk<Reviewer> _desk = new();

    private readonly CardHandle<PullRequest> _pullRequest;

    private readonly CardHandle<CiResult> _ci;

    private readonly CardHandle<ReviewChecklist> _checklist;

    private readonly Channel<Posted> _thread = Channel.CreateUnbounded<Posted>();

    private readonly Task _delivery;

    private readonly AutonomousReviewer _reviewer;

    public PullRequestReviewRoom(IReviewMind mind, ReviewChecklist checklist)
    {
        // Доставка подписана раньше всех: ни одно решение не потеряется
        var events = _desk.EventsAsync();
        _delivery = Task.Run(() => DeliverAsync(events));

        _reviewer = new AutonomousReviewer(_desk, mind);

        // Пока нет PR и сборки — стол не готов, ревьюер не дёргается
        _pullRequest = _desk.Connect<GitHub, PullRequest>();
        _ci = _desk.Connect<Ci, CiResult>();

        _checklist = _desk.Connect<Checklist, ReviewChecklist>();
        _checklist.Set(checklist);
    }

    /// <summary>Стол ревью. Человек может сесть рядом с агентом.</summary>
    public LiveDesk<Reviewer> Desk => _desk;

    /// <summary>Что ушло в GitHub.</summary>
    public ChannelReader<Posted> Thread => _thread.Reader;

    /// <summary>GitHub: новый коммит. Сборка началась.</summary>
    public void Pushed(PullRequest pullRequest)
    {
        _ci.MarkUpdating();
        _pullRequest.Set(pullRequest);
    }

    /// <summary>Сборка закончилась.</summary>
    public void CiFinished(string headSha, CiOutcome outcome)
    {
        _ci.Set(new CiResult(headSha, outcome));
    }

    public async ValueTask DisposeAsync()
    {
        await _reviewer.DisposeAsync();

        // Стол закрыт — поток событий кончился, доставка тоже
        await _desk.DisposeAsync();
        await _delivery;

        _thread.Writer.TryComplete();
    }

    // Решение ревьюера — в GitHub, к тому коммиту, на котором оно принято
    private async Task DeliverAsync(IAsyncEnumerable<DeskEvent<Reviewer>> events)
    {
        await foreach (var e in events)
        {
            if (e is Decided<Reviewer, ReviewStep> decided)
            {
                var headSha = decided.Decision.Basis.Get<PullRequest>()!.HeadSha;
                _thread.Writer.TryWrite(new Posted(headSha, decided.Decision.Value));
            }
        }
    }
}
