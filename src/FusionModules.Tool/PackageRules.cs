using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// What convert knows of particular packages, in one place: each where the inventory has no fact to
/// decide by. The inventory sees a hosted service, a scheme's name and handler, a statement's text;
/// it does not see that a package allows one of a thing per process, or what a registration call
/// configures besides its consumers, or which call registers a scheme under which default name.
///
/// | Rule | Packages | What the inventory has instead, and why it is not enough |
/// |---|---|---|
/// | <see cref="OncePerProcess"/> | MassTransit, Quartz, Hangfire, Rebus, NServiceBus, Wolverine | each service's hosted services by type; not that a second one of the type fails the start or runs twice |
/// | <see cref="IsMultiBus"/> | MassTransit | the hosted service once per bus; not that AddMassTransit&lt;IBus, Bus&gt; gives each module its own |
/// | <see cref="Outbox"/>, <see cref="Saga"/>, <see cref="SagaRepository"/>, <see cref="Scheduler"/> | MassTransit (EF outbox, sagas), Quartz, Hangfire | the bus's hosted service; not what its registration configures besides consumers |
/// | <see cref="SchemeRegistration"/>, <see cref="DefaultScheme"/>, <see cref="SchemeConstant"/> | ASP.NET Core's authentication handlers | each scheme's name and handler; not the line that registers it, nor the default name a call without one takes |
/// </summary>
internal static partial class PackageRules
{
    /// <summary>A package's hosted service one process has one of: a bus, a scheduler.</summary>
    [GeneratedRegex(@"MassTransit|Quartz|Hangfire|Rebus|NServiceBus|Wolverine")]
    public static partial Regex OncePerProcess { get; }

    /// <summary>
    /// MassTransit's MultiBus — AddMassTransit&lt;IXBus, XBus&gt; in every module — registers its hosted
    /// service once for every bus: one process, one MassTransitHostedService, each module its own bus.
    /// </summary>
    public static bool IsMultiBus(string type, IEnumerable<string> statements) =>
        type.Contains("MassTransit", StringComparison.Ordinal) && statements.All(statement => AddMassTransitCall.IsMatch(statement));

    /// <summary>A bus registration's transactional outbox, by the DbContext it binds.</summary>
    [GeneratedRegex(@"AddEntityFrameworkOutbox<\s*([\w.]+)\s*>")]
    public static partial Regex Outbox { get; }

    /// <summary>A saga added by its types, or sagas found by an assembly scan.</summary>
    [GeneratedRegex(@"AddSagaStateMachine<\s*([\w.]+)\s*,\s*([\w.]+)\s*>|AddSagaStateMachines\s*\(")]
    public static partial Regex Saga { get; }

    /// <summary>A saga's EF repository.</summary>
    [GeneratedRegex(@"EntityFrameworkRepository|ExistingDbContext")]
    public static partial Regex SagaRepository { get; }

    /// <summary>A message scheduler a bus's transport has.</summary>
    [GeneratedRegex(@"Add(Quartz|Delayed|Hangfire)\w*(Consumers|MessageScheduler)\b|Use\w*MessageScheduler\b")]
    public static partial Regex Scheduler { get; }

    /// <summary>A call that registers an authentication scheme, its handler's kind in the first group.</summary>
    [GeneratedRegex(@"\.Add(JwtBearer|Cookie|OpenIdConnect|Negotiate|Certificate|Scheme)\s*(<[^>]*>)?\s*\(")]
    public static partial Regex SchemeRegistration { get; }

    /// <summary>The name a registration without one takes: AddJwtBearer() is "Bearer".</summary>
    public static bool DefaultScheme(string handler, string name) =>
        (handler, name) is ("JwtBearer", "Bearer") or ("Cookie", "Cookies") or ("OpenIdConnect", "OpenIdConnect") or ("Negotiate", "Negotiate") or ("Certificate", "Certificate");

    /// <summary>A handler's Defaults constant for the scheme of this name.</summary>
    public static bool SchemeConstant(string constant, string name) =>
        (constant, name) switch
        {
            ("JwtBearerDefaults.AuthenticationScheme", "Bearer") => true,
            ("CookieAuthenticationDefaults.AuthenticationScheme", "Cookies") => true,
            ("OpenIdConnectDefaults.AuthenticationScheme", "OpenIdConnect") => true,
            ("NegotiateDefaults.AuthenticationScheme", "Negotiate") => true,
            ("CertificateAuthenticationDefaults.AuthenticationScheme", "Certificate") => true,
            _ => false,
        };

    [GeneratedRegex(@"AddMassTransit\s*<")]
    private static partial Regex AddMassTransitCall { get; }
}
