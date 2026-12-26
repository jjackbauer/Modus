using Wip.Factory.Contracts.Identifiers;

namespace Wip.Factory.Adaptation;

public enum RoutingMode { Economy, Expert, Sticky, Consult }
public enum RouteKind { Primary, Consultation, Escalated, IndependentReview }
public sealed record ModelTariff(ModelId Model, int Cached, int Fresh, int Output)
{
    public long Cost(int hit, int miss, int output) =>
        checked((long)Cached * hit + (long)Fresh * miss + (long)Output * output);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Model.Value) || Cached <= 0 || Fresh < Cached ||
            Output <= 0 || Fresh > 1_000_000 || Output > 1_000_000)
            throw new InvalidDataException("invalid model tariff");
    }
}

public sealed record RoutingPolicy(int Version, RoutingMode Mode, ModelTariff Primary,
    ModelTariff? Expert = null, int EscalateAfter = 2, bool ExpertReview = false, int InterventionLimit = 2, bool ThinkingExpert = false)
{
    public static RoutingPolicy Default => new(1, RoutingMode.Economy, new(new("deepseek-flash"), 3, 150, 600));

    public void Validate()
    {
        Primary.Validate();
        Expert?.Validate();
        if (Version != 1 || !Enum.IsDefined(Mode) || EscalateAfter < 1 || InterventionLimit is < 1 or > 14 ||
            (ThinkingExpert ? Primary.Model.Value != "deepseek-flash" || Expert != Primary :
                Expert?.Model == Primary.Model) ||
            ((Mode != RoutingMode.Economy || ExpertReview) && Expert == null))
            throw new InvalidDataException("invalid route policy");
    }
}

public sealed record RoutingSignal(int RepeatedFailures, int FormatFailures, bool IndependentReview,
    bool VerifiedProgress, bool ConsultationUsed, int Interventions);
public sealed record ModelRoute(ModelTariff Tariff, RouteKind Kind);

/// <summary>State belongs to the active decision, never to a global model session.</summary>
public sealed class ModelRouter(RoutingPolicy policy)
{
    public ModelRoute Select(RoutingSignal signal)
    {
        policy.Validate();
        if (signal.IndependentReview && policy.ExpertReview)
            return new(policy.Expert!, RouteKind.IndependentReview);
        if (policy.Mode == RoutingMode.Expert) return new(policy.Expert!, RouteKind.Escalated);
        if (policy.Mode == RoutingMode.Economy || signal.VerifiedProgress ||
            signal.Interventions >= policy.InterventionLimit ||
            (signal.FormatFailures == 0 && signal.RepeatedFailures < policy.EscalateAfter))
            return new(policy.Primary, RouteKind.Primary);
        if (policy.Mode == RoutingMode.Consult && !signal.ConsultationUsed && !signal.IndependentReview)
            return new(policy.Expert!, RouteKind.Consultation);
        return new(policy.Expert!, RouteKind.Escalated);
    }
}
