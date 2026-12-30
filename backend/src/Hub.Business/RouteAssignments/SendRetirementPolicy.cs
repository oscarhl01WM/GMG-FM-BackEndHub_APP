namespace Hub.Business.RouteAssignments;

public enum RetirementSendAction { CancelBeforeRetiring, Wait, Unavailable }

/// <summary>Una barrera solo se cancela cuando aún no se ha marcado el despacho.</summary>
public static class SendRetirementPolicy
{
    public static RetirementSendAction Decide(string? state) => state switch
    {
        "queued" => RetirementSendAction.CancelBeforeRetiring,
        "dispatching" or "unknown" => RetirementSendAction.Wait,
        _ => RetirementSendAction.Unavailable
    };
}
