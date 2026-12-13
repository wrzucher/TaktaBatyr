namespace TaktaBatyr.Samples.CarConsultant;

// ─────────────────────────────────────────
// Внешние роли: авторы карточек, сами не решают
// ─────────────────────────────────────────

/// <summary>Клиент в чате.</summary>
public sealed class Client : IRole;

/// <summary>Книжка консультанта: что делать в какой ситуации.</summary>
public sealed class Books : IRole;

// ─────────────────────────────────────────
// Роли, которые решают. У каждой свой стол
// ─────────────────────────────────────────

/// <summary>Классификатор: в какой ситуации разговор.</summary>
public sealed class Classifier : IRole<Situation>;

/// <summary>Консультант по машинам: отвечает клиенту или передаёт менеджеру.</summary>
public sealed class Consultant : IRole<ConsultantStep>;

/// <summary>Менеджер — человек: подхватывает горячего клиента.</summary>
public sealed class Manager : IRole<ManagerStep>;

// ─────────────────────────────────────────
// Карточки
// ─────────────────────────────────────────

public enum Speaker
{
    Client,

    Consultant,

    Manager,
}

public sealed record Message(
    Speaker From,
    string Text);

/// <summary>Переписка с клиентом.</summary>
public sealed record Conversation(IReadOnlyList<Message> Messages)
{
    public string? LastClientText => Messages.LastOrDefault(message => message.From == Speaker.Client)?.Text;
}

public enum SituationKind
{
    Question,

    PriceQuestion,

    HotLead,
}

/// <summary>Решение классификатора. На столе консультанта — карточка.</summary>
public sealed record Situation(
    SituationKind Kind,
    string Reason);

/// <summary>Указание книжки на ситуацию.</summary>
/// <param name="Goal">Что сделать в этом ответе. Для ИИ — часть промпта.</param>
/// <param name="HandOff">Передать менеджеру.</param>
public sealed record StageInstruction(
    string Goal,
    bool HandOff);

/// <summary>Карточка на столе менеджера: горячий клиент.</summary>
public sealed record Handoff(
    string Reason,
    Conversation Conversation);

// ─────────────────────────────────────────
// Решения
// ─────────────────────────────────────────

public abstract record ConsultantStep;

public sealed record Reply(string Text) : ConsultantStep;

public sealed record Escalate(string Reason) : ConsultantStep;

public abstract record ManagerStep;

public sealed record ManagerReply(string Text) : ManagerStep;
