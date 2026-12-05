using TeknikServis.Core.Domain;

namespace TeknikServis.Core.Rules;

/// <summary>
/// PRD §3.2 durum geçiş tablosu. İş katmanında izin listesi olarak uygulanır (§14.2).
/// </summary>
public static class ServiceStatusRules
{
    private static readonly IReadOnlyDictionary<ServiceStatus, ServiceStatus[]> Allowed =
        new Dictionary<ServiceStatus, ServiceStatus[]>
        {
            [ServiceStatus.Accepted] = [ServiceStatus.Inspecting],
            [ServiceStatus.Inspecting] = [ServiceStatus.AwaitingApproval, ServiceStatus.InRepair, ServiceStatus.AtExternalService, ServiceStatus.ReadyForDelivery],
            [ServiceStatus.AwaitingApproval] = [ServiceStatus.InRepair, ServiceStatus.Inspecting, ServiceStatus.ReadyForDelivery],
            [ServiceStatus.InRepair] = [ServiceStatus.AwaitingApproval, ServiceStatus.AwaitingParts, ServiceStatus.AtExternalService, ServiceStatus.ReadyForDelivery],
            [ServiceStatus.AwaitingParts] = [ServiceStatus.InRepair, ServiceStatus.AtExternalService, ServiceStatus.ReadyForDelivery],
            [ServiceStatus.AtExternalService] = [ServiceStatus.Inspecting, ServiceStatus.InRepair, ServiceStatus.AwaitingParts, ServiceStatus.ReadyForDelivery],
            [ServiceStatus.ReadyForDelivery] = [ServiceStatus.InRepair, ServiceStatus.Shipped, ServiceStatus.Delivered],
            [ServiceStatus.Shipped] = [ServiceStatus.Delivered, ServiceStatus.ReadyForDelivery],
            [ServiceStatus.Delivered] = [],
            [ServiceStatus.Cancelled] = [],
        };

    public static IReadOnlyList<ServiceStatus> NextStatuses(ServiceStatus from) => Allowed[from];

    public static bool CanTransition(ServiceStatus from, ServiceStatus to) => Allowed[from].Contains(to);

    /// <summary>Teslim edilmemiş ve iptal edilmemiş servis "açık" sayılır.</summary>
    public static bool IsOpen(ServiceStatus s) => s is not (ServiceStatus.Delivered or ServiceStatus.Cancelled);

    /// <summary>Cihaz çıkışı yapılmış mı (elden teslim veya kargo).</summary>
    public static bool HasExited(ServiceStatus s) => s is ServiceStatus.Shipped or ServiceStatus.Delivered;

    /// <summary>Hatalı açılan servis yalnızca cihaz çıkışı yapılmamışken iptal edilebilir.</summary>
    public static bool CanCancel(ServiceStatus s) => s is not (ServiceStatus.Shipped or ServiceStatus.Delivered or ServiceStatus.Cancelled);

    /// <summary>Teslime hazır geçişinde kaynak duruma göre izin verilen sonuçlar.</summary>
    public static bool IsOutcomeAllowedFrom(ServiceStatus from, ServiceOutcome outcome) => from switch
    {
        ServiceStatus.Inspecting or ServiceStatus.AwaitingApproval or ServiceStatus.AwaitingParts
            => outcome == ServiceOutcome.ReturnedUnrepaired,
        ServiceStatus.InRepair or ServiceStatus.AtExternalService => true,
        _ => false,
    };
}
