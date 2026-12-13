using System.Runtime.CompilerServices;

namespace TaktaBatyr.Samples.PullRequestReview;

/// <summary>Голова ревьюера: смотрит файл, даёт замечания.</summary>
/// <remarks>Здесь будет ИИ. Сколько шагов и вызовов внутри — его дело, стол видит только решения.</remarks>
public interface IReviewMind
{
    IAsyncEnumerable<ReviewComment> InspectAsync(
        ChangedFile file,
        ReviewChecklist checklist,
        CancellationToken ct);
}

/// <summary>Голова по правилам: строка содержит шаблон — замечание.</summary>
public sealed class RuleReviewMind : IReviewMind
{
    public async IAsyncEnumerable<ReviewComment> InspectAsync(
        ChangedFile file,
        ReviewChecklist checklist,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();

        for (var index = 0; index < file.AddedLines.Count; index++)
        {
            foreach (var rule in checklist.Rules)
            {
                if (file.AddedLines[index].Contains(rule.Pattern, StringComparison.Ordinal))
                {
                    yield return new ReviewComment(file.Path, index + 1, rule.Advice);
                }
            }
        }
    }
}
