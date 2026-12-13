namespace TaktaBatyr.Samples.PullRequestReview;

// ─────────────────────────────────────────
// Внешние роли: авторы карточек
// ─────────────────────────────────────────

/// <summary>GitHub: сам PR.</summary>
public sealed class GitHub : IRole;

/// <summary>Сборка. Пока собирает — карточка обновляется, стол не готов.</summary>
public sealed class Ci : IRole;

/// <summary>Книжка ревьюера: правила.</summary>
public sealed class Checklist : IRole;

/// <summary>Ревьюер: замечания и вердикт.</summary>
public sealed class Reviewer : IRole<ReviewStep>;

// ─────────────────────────────────────────
// Карточки
// ─────────────────────────────────────────

public sealed record ChangedFile(
    string Path,
    IReadOnlyList<string> AddedLines);

public sealed record PullRequest(
    int Number,
    string HeadSha,
    IReadOnlyList<ChangedFile> Files);

public enum CiOutcome
{
    Passed,

    Failed,
}

public sealed record CiResult(
    string HeadSha,
    CiOutcome Outcome);

public sealed record ReviewRule(
    string Pattern,
    string Advice);

public sealed record ReviewChecklist(IReadOnlyList<ReviewRule> Rules);

// ─────────────────────────────────────────
// Решения. К какому коммиту — видно по снимку стола в решении
// ─────────────────────────────────────────

public abstract record ReviewStep;

public sealed record ReviewComment(
    string Path,
    int Line,
    string Text) : ReviewStep;

public enum VerdictKind
{
    Approve,

    RequestChanges,
}

public sealed record ReviewVerdict(
    VerdictKind Kind,
    string Summary) : ReviewStep;
