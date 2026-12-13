namespace TaktaBatyr.Samples.CarConsultant;

/// <summary>Книжка консультанта: указание на каждую ситуацию. Код, не ИИ.</summary>
public static class ConsultantBook
{
    public static StageInstruction For(SituationKind kind)
    {
        return kind switch
        {
            SituationKind.PriceQuestion => new StageInstruction(
                "Назови вилку цен и спроси город.",
                HandOff: false),

            SituationKind.HotLead => new StageInstruction(
                "Клиент готов купить: передай менеджеру.",
                HandOff: true),

            _ => new StageInstruction(
                "Ответь коротко и спроси, какую машину ищет.",
                HandOff: false),
        };
    }
}
