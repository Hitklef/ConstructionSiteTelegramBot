using IBK.Bots.Testing;

namespace IBK.Bots.Security.Tests.Contracts;

/// <summary>
/// The two contract suites run against the platform's own demo module (plan/24 §4, plan/23 §4): the proof that the
/// suites work before the first real module of part 13 subclasses them, and the example of how to.
/// </summary>
public sealed class DemoModuleSecurityContractTests : SecurityContractTests<DemoModule>
{
    protected override DemoModule CreateModule() => new();
}

/// <summary>The demo module with the status provider every real module owes the platform.</summary>
public sealed class DemoModuleNotificationContractTests : NotificationContractTests<DemoModule>
{
    protected override DemoModule CreateModule() => new(status: new TestStatusProvider());
}
