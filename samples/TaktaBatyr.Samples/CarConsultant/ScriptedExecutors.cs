using System.Runtime.CompilerServices;

namespace TaktaBatyr.Samples.CarConsultant;

/// <summary>Классификатор по ключевым словам.</summary>
/// <remarks>Здесь будет ИИ: промпт классификатора, ответ — <see cref="Situation"/>.</remarks>
public sealed class KeywordClassifier : IExecutor<Classifier, Situation>
{
    public async IAsyncEnumerable<Situation> DecideAsync(
        Desk<Classifier> desk,
        Guid thinkingId,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();

        var text = desk.Get<Conversation>()?.LastClientText?.ToLowerInvariant() ?? string.Empty;

        if (ContainsAny(text, "беру", "куплю", "менеджер"))
        {
            yield return new Situation(SituationKind.HotLead, "Клиент готов купить.");
        }
        else if (ContainsAny(text, "сколько", "цена", "стоит"))
        {
            yield return new Situation(SituationKind.PriceQuestion, "Спрашивает цену.");
        }
        else
        {
            yield return new Situation(SituationKind.Question, "Общий вопрос.");
        }
    }

    private static bool ContainsAny(string text, params string[] words)
    {
        return words.Any(word => text.Contains(word, StringComparison.Ordinal));
    }
}

/// <summary>Консультант по указанию книжки.</summary>
/// <remarks>
/// Здесь будет ИИ: указание книжки и переписка — промпт, ответ — <see cref="ConsultantStep"/>.
/// </remarks>
public sealed class BookConsultant : IExecutor<Consultant, ConsultantStep>
{
    public async IAsyncEnumerable<ConsultantStep> DecideAsync(
        Desk<Consultant> desk,
        Guid thinkingId,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();

        var situation = desk.Get<Situation>();
        var instruction = desk.Get<StageInstruction>();

        // Не знаем ситуации — молчим
        if (situation is null || instruction is null)
        {
            yield break;
        }

        if (instruction.HandOff)
        {
            yield return new Escalate(situation.Reason);
            yield break;
        }

        yield return situation.Kind == SituationKind.PriceQuestion
            ? new Reply("От 10 до 15 млн тенге. В каком вы городе?")
            : new Reply("Подскажу. Какую машину ищете?");
    }
}
