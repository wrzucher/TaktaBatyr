using System.Reflection;
using FocusBatyr;

namespace TaktaBatyr;

public static class Registration
{
    /// <summary>Attach attributed decisions to the existing FocusBatyr configuration.</summary>
    public static FocusBatyrBuilder AiDecisionsFromAssemblyOf<T>(
        this FocusBatyrBuilder builder,
        int maxAttempts = 1,
        Action<AiEvent>? onEvent = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);
        var registered = new HashSet<(Type Role, Type Source)>();
        foreach (var decision in typeof(T).Assembly.GetTypes().Where(t => !t.ContainsGenericParameters))
        {
            var roles = Arguments(decision, typeof(ProvidedByAttribute<>));
            if (roles.Length == 0)
                continue;

            var floors = Arguments(decision, typeof(LivesOnAttribute<>));
            if (roles.Length != 1 || floors.Length != 1 || decision.IsAbstract)
                throw new InvalidOperationException(
                    $"{decision.Name} must be concrete with one [ProvidedBy] and one [LivesOn].");

            var role = roles[0];
            var inputs = Arguments(role, typeof(UsesAttribute<>));
            var choices = Choice.For(decision);
            var sources = inputs.Union(choices.Select(c => c.Source)).ToArray();

            foreach (var source in sources)
            {
                if (registered.Add((role, source)))
                    Allow.MakeGenericMethod(role, source)
                        .CreateDelegate<Func<FocusBatyrBuilder, FocusBatyrBuilder>>()(builder);
            }

            Register.MakeGenericMethod(role, floors[0], decision)
                .CreateDelegate<Action<FocusBatyrBuilder, Plan>>()(
                    builder, new Plan(inputs, sources, choices, maxAttempts, onEvent));
        }

        return builder;
    }

    private static readonly MethodInfo Allow =
        typeof(FocusBatyrBuilder).GetMethod(nameof(FocusBatyrBuilder.AllowAsIs))!;

    private static readonly MethodInfo Register = typeof(Registration)
        .GetMethod(nameof(RegisterDecision), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static Type[] Arguments(Type type, Type attribute) =>
        type.CustomAttributes
            .Where(a => a.AttributeType.IsGenericType && a.AttributeType.GetGenericTypeDefinition() == attribute)
            .Select(a => a.AttributeType.GenericTypeArguments[0])
            .ToArray();

    private static void RegisterDecision<TRole, TFloor, TDecision>(FocusBatyrBuilder builder, Plan plan)
        where TRole : IView
        where TFloor : IFloor
        where TDecision : class
    {
        var provider = new DecisionProvider<TRole, TDecision>(plan);
        builder.Provide<TRole, TFloor, TDecision>(provider.DecideAsync<TFloor>);
    }
}

internal sealed record Plan(
    Type[] Inputs,
    Type[] Sources,
    Choice[] Choices,
    int MaxAttempts,
    Action<AiEvent>? OnEvent);
