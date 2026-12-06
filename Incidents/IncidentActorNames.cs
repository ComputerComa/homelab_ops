namespace HomelabOps.Incidents;

public sealed class IncidentActorNames(IConfiguration configuration)
{
    public string Display(string actor) =>
        actor == configuration["IncidentActors:HermesOAuthActor"] ? "Hermes" :
        actor.StartsWith("oauth:", StringComparison.Ordinal) ? "Junctio (OAuth)" : actor;
}
