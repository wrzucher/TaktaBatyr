namespace TaktaBatyr.Samples.PullRequestReview;

/// <summary>Автономный ревьюер: сам решает, когда и что смотреть.</summary>
/// <remarks>
/// Свободное место, не <c>Attach</c>: стол не требует от него ответа, ход его не ждёт. Он сам следит за
/// событиями стола и смотрит, когда сборка прошла и коммит новый. Новый коммит посреди ревью — досматривает
/// текущий файл и бросает: вердикт старому коммиту никому не нужен.
/// </remarks>
public sealed class AutonomousReviewer : IAsyncDisposable
{
    private readonly Seat<Reviewer, ReviewStep> _seat;

    private readonly IReviewMind _mind;

    private readonly CancellationTokenSource _stop = new();

    private readonly Task _life;

    // Память агента: какой коммит уже посмотрел
    private string? _reviewedSha;

    public AutonomousReviewer(LiveDesk<Reviewer> desk, IReviewMind mind, string name = "reviewer")
    {
        _mind = mind;

        // Подписка сразу, жизнь — в фоне
        var events = desk.EventsAsync(_stop.Token);
        _seat = desk.Sit<Reviewer, ReviewStep>(name, SeatMode.Free);
        _life = Task.Run(() => LiveAsync(events));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _life;
        await _seat.DisposeAsync();
        _stop.Dispose();
    }

    private async Task LiveAsync(IAsyncEnumerable<DeskEvent<Reviewer>> events)
    {
        try
        {
            await foreach (var e in events)
            {
                // Стол готов — сам решает, стоит ли смотреть
                if (e is DeskReady<Reviewer> ready && WorthReviewing(ready.Desk))
                {
                    await ReviewAsync(ready.Desk.Version);
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // Агент остановлен
        }
    }

    // Есть PR, сборка этого коммита закончилась, и этот коммит ещё не смотрел
    private bool WorthReviewing(Desk<Reviewer> desk)
    {
        var pullRequest = desk.Get<PullRequest>();
        var ci = desk.Get<CiResult>();

        return pullRequest is not null
            && ci?.HeadSha == pullRequest.HeadSha
            && pullRequest.HeadSha != _reviewedSha;
    }

    private async Task ReviewAsync(long deskVersion)
    {
        // Стол уже ушёл вперёд — о новом придёт свой DeskReady
        await using var thinking = await _seat.TryThinkAsync(deskVersion);

        if (thinking is null)
        {
            return;
        }

        try
        {
            if (await ReviewFilesAsync(thinking))
            {
                _reviewedSha = thinking.Basis.Get<PullRequest>()!.HeadSha;
            }
            else
            {
                thinking.Abandon();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            thinking.Abandon();
        }
        catch (Exception error)
        {
            // Ошибка головы уходит событием ThinkingFailed
            thinking.Fail(error);
        }
    }

    // Вернёт false, если бросил: пришёл новый коммит
    private async Task<bool> ReviewFilesAsync(Thinking<Reviewer, ReviewStep> thinking)
    {
        var desk = thinking.Basis;
        var pullRequest = desk.Get<PullRequest>()!;
        var checklist = desk.Get<ReviewChecklist>() ?? new ReviewChecklist([]);

        // Сборка красная — построчно не смотрит
        if (desk.Get<CiResult>()!.Outcome == CiOutcome.Failed)
        {
            thinking.Decide(new ReviewVerdict(VerdictKind.RequestChanges, "Сначала почините сборку."));
            return true;
        }

        var comments = 0;

        foreach (var file in pullRequest.Files)
        {
            // Новый коммит — дальше смотреть незачем. Текущий файл досмотрен, замечания к нему ушли
            if (thinking.Superseded.IsCancellationRequested)
            {
                return false;
            }

            await foreach (var comment in _mind.InspectAsync(file, checklist, _stop.Token))
            {
                thinking.Decide(comment);
                comments++;
            }
        }

        if (thinking.Superseded.IsCancellationRequested)
        {
            return false;
        }

        thinking.Decide(comments == 0
            ? new ReviewVerdict(VerdictKind.Approve, "Замечаний нет.")
            : new ReviewVerdict(VerdictKind.RequestChanges, $"Замечаний: {comments}."));

        return true;
    }
}
