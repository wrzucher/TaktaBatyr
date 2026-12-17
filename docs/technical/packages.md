# TaktaBatyr

Both packages target .NET 10.

- **TaktaBatyr.Abstractions** contains `ISpecialist<TRequest, TResult>`. The application defines the request and result types. This package has no package dependencies.
- **TaktaBatyr** registers typed decisions in FocusBatyr. The application supplies an `IAiExecutor` and controls the model, transport and execution policy.

Install either package independently. Install both when a specialist uses AI decisions internally.

[Working example](https://github.com/wrzucher/TaktaBatyr/tree/main/samples/Decisions) · [Decision API](https://github.com/wrzucher/TaktaBatyr/blob/main/docs/technical/ai-v1.md)
