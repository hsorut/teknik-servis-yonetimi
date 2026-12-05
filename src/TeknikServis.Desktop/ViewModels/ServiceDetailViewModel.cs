using System.Windows.Media.Imaging;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;
using TeknikServis.Desktop.Infrastructure;
using TeknikServis.Infrastructure;
using TeknikServis.Infrastructure.Files;

namespace TeknikServis.Desktop.ViewModels;

public sealed class PhotoTile
{
    public required PhotoDto Photo { get; init; }
    public BitmapSource? Thumbnail { get; init; }
    public string FullPath { get; init; } = "";
}

/// <summary>
/// Servis detayı: özet, inceleme/teklif/onay, işlem ve parçalar, tahsilatlar, teslim/kargo, belgeler ve geçmiş.
/// Mevcut durumda yapılabilen ana işlem görünür (PRD §2). Tüm kurallar iş katmanında ayrıca denetlenir.
/// </summary>
public sealed class ServiceDetailViewModel : PageViewModel
{
    private readonly long _id;
    private ServiceDetail? _d;
    private IReadOnlyList<PhotoTile> _photos = [];
    private string? _inspectionNote;

    public ServiceDetailViewModel(long id, bool justCreated = false)
    {
        _id = id;
        JustCreated = justCreated;
        PrimaryCommand = new AsyncCommand(PrimaryAsync, () => PrimaryText is not null);
        Do = new AsyncCommand(p => ExecuteAsync(p as string));
        RefundPaymentCommand = new AsyncCommand(p => p is CashMovementDto m ? MovementActionAsync("refund", m, false) : Task.CompletedTask);
        CorrectPaymentCommand = new AsyncCommand(p => p is CashMovementDto m ? MovementActionAsync("correct", m, false) : Task.CompletedTask);
        RefundExpenseCommand = new AsyncCommand(p => p is CashMovementDto m ? MovementActionAsync("refund", m, true) : Task.CompletedTask);
        CorrectExpenseCommand = new AsyncCommand(p => p is CashMovementDto m ? MovementActionAsync("correct", m, true) : Task.CompletedTask);
        PartAction = new AsyncCommand(PartActionAsync);
        OpenDocumentCommand = new AsyncCommand(async p => { if (p is DocumentDto doc) await OpenDocumentAsync(doc.Id); });
        OpenPhotoCommand = new RelayCommand(p => { if (p is PhotoTile t) Views.PhotoViewer.Show(t.FullPath, $"{D?.ServiceNumber} – {t.Photo.OriginalName}"); });
        OpenServiceCommand = new AsyncCommand(async p => { if (p is long sid) await AppHost.Navigator.NavigateAsync(new ServiceDetailViewModel(sid)); });
        OpenCustomerCommand = new AsyncCommand(async () => { if (D is not null) await AppHost.Navigator.NavigateAsync(new CustomerDetailViewModel(D.CustomerId)); });
        SaveNoteCommand = new AsyncCommand(async () =>
        {
            if (await RunAsync(() => AppHost.Services.Workflow.SetInspectionNoteAsync(_id, InspectionNote))) AppHost.Notifier.Show("İnceleme notu kaydedildi.");
        });
    }

    public override string Title => D is null ? "Servis" : $"Servis {D.ServiceNumber}";
    public override NavSection Section => NavSection.Services;
    public bool JustCreated { get; private set; }

    public ServiceDetail? D { get => _d; private set { if (Set(ref _d, value)) RaiseAll(); } }
    public IReadOnlyList<PhotoTile> Photos { get => _photos; private set => Set(ref _photos, value); }
    public string? InspectionNote { get => _inspectionNote; set => Set(ref _inspectionNote, value); }

    public AsyncCommand PrimaryCommand { get; }
    public AsyncCommand Do { get; }
    public AsyncCommand RefundPaymentCommand { get; }
    public AsyncCommand CorrectPaymentCommand { get; }
    public AsyncCommand RefundExpenseCommand { get; }
    public AsyncCommand CorrectExpenseCommand { get; }
    public AsyncCommand PartAction { get; }
    public AsyncCommand OpenDocumentCommand { get; }
    public RelayCommand OpenPhotoCommand { get; }
    public AsyncCommand OpenServiceCommand { get; }
    public AsyncCommand OpenCustomerCommand { get; }
    public AsyncCommand SaveNoteCommand { get; }

    // ───────────── Durum bayrakları ─────────────
    private ServiceStatus S => D?.Status ?? ServiceStatus.Cancelled;
    public bool IsOpen => D?.IsOpen == true;
    public bool NeedsApprovalDecision => D is { ApprovalRequirement: ApprovalRequirement.Undecided } && S is ServiceStatus.Accepted or ServiceStatus.Inspecting;
    public bool CanCreateQuote => S is ServiceStatus.Inspecting or ServiceStatus.AwaitingApproval or ServiceStatus.InRepair && D?.ApprovalRequirement != ApprovalRequirement.NotRequired;
    public bool CanRecordDecision => S == ServiceStatus.AwaitingApproval && D?.CurrentQuote is { Decision: null };
    public bool CanStartRepair => S is ServiceStatus.Inspecting or ServiceStatus.AwaitingApproval or ServiceStatus.AwaitingParts && D?.CanRepair == true;
    public bool CanBackToInspection => S == ServiceStatus.AwaitingApproval;
    public bool CanWaitParts => S == ServiceStatus.InRepair;
    public bool CanSendExternal => S is ServiceStatus.Inspecting or ServiceStatus.InRepair or ServiceStatus.AwaitingParts;
    public bool CanReturnExternal => S == ServiceStatus.AtExternalService;
    public bool CanComplete => S is ServiceStatus.Inspecting or ServiceStatus.AwaitingApproval or ServiceStatus.AwaitingParts or ServiceStatus.InRepair or ServiceStatus.AtExternalService;
    public bool CanReturnToRepair => S == ServiceStatus.ReadyForDelivery;
    public bool CanExit => S == ServiceStatus.ReadyForDelivery;
    public bool IsShipped => S == ServiceStatus.Shipped;
    public bool CanCancel => D is not null && ServiceStatusRules.CanCancel(S);
    public bool CanAddPayment => D is not null && S != ServiceStatus.Cancelled && (D.Balance.RemainingKurus is null || D.Balance.RemainingKurus > 0);
    public bool CanConsumePart => S is ServiceStatus.InRepair or ServiceStatus.AwaitingParts or ServiceStatus.AtExternalService;
    public bool CanWarranty => S == ServiceStatus.Delivered;
    public bool CanCorrectIntake => IsOpen && !ServiceStatusRules.HasExited(S);
    public bool CanDeliveryDoc => S is ServiceStatus.Shipped or ServiceStatus.Delivered && D?.DeliveryMethod is not null;
    public bool CanAcceptanceDoc => S != ServiceStatus.Cancelled;
    public bool HasQuotes => D?.Quotes.Count > 0;

    public string BalanceTitle => D?.Balance.FinalPriceKurus is null ? "Kesin tutar bekleniyor" : D.Balance.IsSettled ? "Ödeme tamam" : D.Balance.RemainingKurus > 0 ? "Kalan borç" : "Fazla tahsilat";
    public string BalanceAmount => D is null ? "" : D.Balance.FinalPriceKurus is null
        ? $"Tahsil edilen {Money.Format(D.Balance.NetCollectedKurus)}"
        : D.Balance.IsSettled ? Money.Format(0) : D.Balance.RemainingKurus > 0 ? Money.Format(D.Balance.RemainingKurus!.Value) : Money.Format(D.Balance.OverpaidKurus!.Value);

    public string ApprovalText => D is null ? "" : D.ApprovalRequirement switch
    {
        ApprovalRequirement.Undecided => "Onay kararı verilmedi",
        ApprovalRequirement.NotRequired => "Onay gerekmiyor",
        _ => D.HasValidApproval ? $"Onaylı teklif: {Money.Format(D.ApprovedPriceKurus ?? 0)}"
            : D.CurrentQuote is { Decision: QuoteDecisionKind.Rejected } ? "Güncel teklif reddedildi"
            : D.CurrentQuote is null ? "Onay gerekiyor – teklif yok" : $"Onay bekleniyor (sürüm {D.CurrentQuote.Version})",
    };

    public string? PrimaryText => D is null ? null : S switch
    {
        ServiceStatus.Accepted => "İncelemeyi başlat",
        ServiceStatus.Inspecting when D.ApprovalRequirement == ApprovalRequirement.Undecided => null,
        ServiceStatus.Inspecting when D.CanRepair => "Onarıma başla",
        ServiceStatus.Inspecting when D.ApprovalRequirement == ApprovalRequirement.Required => "Teklif oluştur",
        ServiceStatus.AwaitingApproval when CanRecordDecision => "Müşteri yanıtını gir",
        ServiceStatus.AwaitingApproval when D.CanRepair => "Onarıma başla",
        ServiceStatus.AwaitingApproval => "Tamirsiz iade hazırla",
        ServiceStatus.InRepair => "Teslime hazırla",
        ServiceStatus.AwaitingParts => D.CanRepair ? "Onarıma dön" : null,
        ServiceStatus.AtExternalService => "Dış servisten dönüş",
        ServiceStatus.ReadyForDelivery => "Elden teslim et",
        ServiceStatus.Shipped => "Alıcı teslim teyidi",
        ServiceStatus.Delivered => "Teslim belgesi",
        _ => null,
    };

    public override async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            var d = await AppHost.Services.ServiceQueries.GetDetailAsync(_id);
            InspectionNote = d.InspectionNote;
            D = d;
            Photos = await Task.Run(() => d.Photos.Select(p =>
            {
                var thumbPath = AppHost.Services.Images.ResolvePath(p.ThumbnailRelativePath);
                BitmapSource? thumb = null;
                try { if (File.Exists(thumbPath)) thumb = ImageStorage.LoadForDisplay(thumbPath, 240); }
                catch (Exception ex) { AppLog.Warn("Önizleme açılamadı: " + ex.GetType().Name); }
                return new PhotoTile { Photo = p, Thumbnail = thumb, FullPath = AppHost.Services.Images.ResolvePath(p.RelativePath) };
            }).ToList());
            if (JustCreated) InfoBanner = $"Servis {d.ServiceNumber} kaydedildi. Kabul fişini oluşturup müşteriye verebilirsiniz.";
            Raise(nameof(Title));
        }, clearErrors: false);
    }

    private async Task Refresh(string? notice = null)
    {
        ErrorBanner = null;
        await LoadAsync();
        if (notice is not null) AppHost.Notifier.Show(notice);
    }

    private Task PrimaryAsync() => S switch
    {
        ServiceStatus.Accepted => ExecuteAsync("inspect"),
        ServiceStatus.Inspecting when D!.CanRepair => ExecuteAsync("repair"),
        ServiceStatus.Inspecting => ExecuteAsync("quote"),
        ServiceStatus.AwaitingApproval when CanRecordDecision => ExecuteAsync("decision"),
        ServiceStatus.AwaitingApproval when D!.CanRepair => ExecuteAsync("repair"),
        ServiceStatus.AwaitingApproval => ExecuteAsync("complete"),
        ServiceStatus.InRepair => ExecuteAsync("complete"),
        ServiceStatus.AwaitingParts => ExecuteAsync("repair"),
        ServiceStatus.AtExternalService => ExecuteAsync("extReturn"),
        ServiceStatus.ReadyForDelivery => ExecuteAsync("deliver"),
        ServiceStatus.Shipped => ExecuteAsync("confirm"),
        ServiceStatus.Delivered => ExecuteAsync("deliveryDoc"),
        _ => Task.CompletedTask,
    };

    private async Task ExecuteAsync(string? action)
    {
        if (D is null || action is null) return;
        var wf = AppHost.Services.Workflow;
        var d = D;
        InfoBanner = null;
        switch (action)
        {
            case "inspect":
                if (await RunAsync(() => wf.StartInspectionAsync(_id))) await Refresh("Teknik inceleme başlatıldı.");
                break;
            case "approvalRequired":
                if (await RunAsync(() => wf.SetApprovalRequirementAsync(_id, ApprovalRequirement.Required))) await Refresh("Bu servis için fiyat onayı gerekecek.");
                break;
            case "approvalNotRequired":
                if (await RunAsync(() => wf.SetApprovalRequirementAsync(_id, ApprovalRequirement.NotRequired))) await Refresh("Onay gerekmiyor olarak işaretlendi.");
                break;
            case "quote":
                if (Dialogs.Show(new QuoteDialogViewModel(_id, (d.Quotes.Count == 0 ? 0 : d.Quotes.Max(q => q.Version)) + 1))) await Refresh("Teklif kaydedildi; servis onay bekliyor.");
                break;
            case "decision":
                if (d.CurrentQuote is { } q && Dialogs.Show(new QuoteDecisionDialogViewModel(q))) await Refresh("Müşteri yanıtı kaydedildi.");
                break;
            case "repair":
                if (await RunAsync(() => wf.StartRepairAsync(_id))) await Refresh("Onarıma başlandı.");
                break;
            case "backToRepair":
                if (Dialogs.Show(new ReasonDialogViewModel("Onarıma dön", "Gerekçe", "Onarıma dön", true, r => wf.StartRepairAsync(_id, r))))
                    await Refresh("Servis onarıma döndü.");
                break;
            case "backToInspection":
                if (Dialogs.Show(new ReasonDialogViewModel("İncelemeye dön", "Not (isteğe bağlı)", "İncelemeye dön", false, r => wf.BackToInspectionAsync(_id, r),
                        "Ret sonrası yeni teklif hazırlamak için incelemeye dönülür.")))
                    await Refresh("Servis incelemeye döndü.");
                break;
            case "parts":
                if (Dialogs.Show(new ReasonDialogViewModel("Parça bekliyor", "Not (ör. sipariş bilgisi)", "Kaydet", false, r => wf.WaitForPartsAsync(_id, r))))
                    await Refresh("Servis parça bekliyor.");
                break;
            case "extSend":
                if (Dialogs.Show(new ExternalSendDialogViewModel(_id, d.CanRepair))) await Refresh("Dış servise gönderim kaydedildi.");
                break;
            case "extReturn":
                if (Dialogs.Show(new ExternalReturnDialogViewModel(_id, d.CanRepair))) await Refresh("Dış servisten dönüş kaydedildi.");
                break;
            case "complete":
                if (Dialogs.Show(new CompleteDialogViewModel(d))) await Refresh("Servis teslime hazır.");
                break;
            case "deliver":
                if (!d.Balance.IsSettled && !WarnUnsettled(d)) return;
                if (Dialogs.Show(new DeliverDialogViewModel(d)))
                {
                    await Refresh("Cihaz teslim edildi.");
                    if (Dialogs.Confirm("Teslim belgesi oluşturulsun mu?", "Teslim belgesi", "Oluştur ve göster", "Daha sonra")) await ExecuteAsync("deliveryDoc");
                }
                break;
            case "ship":
                if (!d.Balance.IsSettled && !WarnUnsettled(d)) return;
                if (Dialogs.Show(new ShipDialogViewModel(d)))
                {
                    await Refresh("Kargo çıkışı kaydedildi.");
                    if (Dialogs.Confirm("\"Kargoya Verildi\" belgesi oluşturulsun mu?", "Kargo belgesi", "Oluştur ve göster", "Daha sonra")) await ExecuteAsync("deliveryDoc");
                }
                break;
            case "confirm":
                if (Dialogs.Show(new DateDialogViewModel("Alıcı teslim teyidi", "Teslim tarihi", "Teyidi kaydet", date => wf.ConfirmShipmentDeliveredAsync(_id, date))))
                    await Refresh("Kargonun alıcıya teslimi kaydedildi.");
                break;
            case "shipReturned":
                if (Dialogs.Show(new ReasonDialogViewModel("İade kargo", "İade gerekçesi", "Teslime hazıra dön", true, r => wf.ShipmentReturnedAsync(_id, r))))
                    await Refresh("Kargo iade olarak kaydedildi; servis teslime hazır.");
                break;
            case "cancel":
                if (Dialogs.Show(new ReasonDialogViewModel("Servisi iptal et", "İptal gerekçesi", "Servisi iptal et", true, r => wf.CancelAsync(_id, r),
                        "Yalnızca hatalı açılmış ve cihaz çıkışı yapılmamış servis iptal edilir. Tahsilat veya stok çıkışı varsa önce iade/geri dönüş kaydedin. Cihaz tamir edilmeden geri verildiyse \"Tamirsiz iade\" kullanın.", danger: true)))
                    await Refresh("Servis iptal edildi.");
                break;
            case "payment":
                if (Dialogs.Show(new PaymentDialogViewModel(d))) await Refresh("Tahsilat kaydedildi.");
                break;
            case "expense":
                if (Dialogs.Show(new CashEntryDialogViewModel(_id) { IsExpense = true })) await Refresh("Gider kaydedildi.");
                break;
            case "consume":
                if (Dialogs.Show(new ConsumePartDialogViewModel(_id))) await Refresh("Parça stoktan düşüldü.");
                break;
            case "need":
                if (Dialogs.Show(new PartNeedDialogViewModel(_id))) await Refresh();
                break;
            case "photos":
                var files = Dialogs.OpenFiles("Fotoğraf ekle", Dialogs.ImageFilter, true);
                if (files.Length > 0 && await RunAsync(() => wf.AddPhotosAsync(_id, files), "Fotoğraflar doğrulanıyor…")) await Refresh($"{files.Length} fotoğraf eklendi.");
                break;
            case "intake":
                if (Dialogs.Show(new IntakeCorrectionDialogViewModel(d)))
                {
                    await Refresh("Kabul bilgisi düzeltildi.");
                    if (d.Documents.Any(x => x.Kind == DocumentKind.AcceptanceReceipt)
                        && Dialogs.Confirm("Kabul fişinin yeni sürümü oluşturulsun mu? Eski sürüm geçmişte kalır.", "Kabul fişi", "Yeni sürüm oluştur", "Hayır"))
                        await CreateVersionAsync(DocumentKind.AcceptanceReceipt, "Kabul bilgisi düzeltildi");
                }
                break;
            case "device":
                var savedModels = await AppHost.Services.Devices.SavedModelsAsync(DeviceType.DjiDrone);
                if (Dialogs.Show(new DeviceEditDialogViewModel(d.Device, savedModels))) await Refresh("Cihaz bilgisi güncellendi.");
                break;
            case "warranty":
                await AppHost.Navigator.NavigateAsync(new NewServiceViewModel(d.CustomerId, d.Id));
                break;
            case "acceptanceDoc":
                await OpenOrCreateAsync(DocumentKind.AcceptanceReceipt);
                break;
            case "acceptanceNew":
                if (Dialogs.Show(new ReasonDialogViewModel("Kabul fişi – yeni sürüm", "Gerekçe", "Yeni sürüm oluştur", true,
                        async r => await CreateVersionCoreAsync(DocumentKind.AcceptanceReceipt, r))))
                    await Refresh("Kabul fişinin yeni sürümü oluşturuldu.");
                break;
            case "deliveryDoc":
                await OpenOrCreateAsync(DocumentKind.DeliveryDocument);
                break;
        }
    }

    private static bool WarnUnsettled(ServiceDetail d)
    {
        var msg = d.Balance.FinalPriceKurus is null
            ? "Kesin ücret girilmemiş."
            : d.Balance.RemainingKurus > 0
                ? $"Kalan borç {Money.Format(d.Balance.RemainingKurus!.Value)}. Net tahsilat kesin ücrete eşit olmadan cihaz çıkışı yapılamaz."
                : $"Fazla tahsilat {Money.Format(d.Balance.OverpaidKurus!.Value)}. Fazla tutar ilgili tahsilata bağlı iade edilmeden çıkış yapılamaz.";
        Dialogs.Warning(msg + "\n\nÖnce Tahsilatlar sekmesinden ödemeyi tamamlayın.", "Ödeme tamamlanmadı");
        return false;
    }

    private async Task OpenOrCreateAsync(DocumentKind kind)
    {
        Core.Application.Documents.DocumentFile? file = null;
        if (!await RunAsync(async () =>
            {
                file = await AppHost.Services.Documents.GetOrCreateAsync(_id, kind);
                // Kargo teslim teyidinden sonra "Teslim Edildi" başlıklı yeni sürüm
                if (kind == DocumentKind.DeliveryDocument && D?.Status == ServiceStatus.Delivered && file.Title == "Kargoya Verildi")
                    file = await AppHost.Services.Documents.CreateVersionAsync(_id, kind, "Alıcı teslim teyidi");
            }, "Belge hazırlanıyor…")) return;
        await Refresh();
        Views.DocumentPreviewWindow.Show(file!);
    }

    private async Task CreateVersionAsync(DocumentKind kind, string reason)
    {
        Core.Application.Documents.DocumentFile? file = null;
        if (await RunAsync(async () => file = await CreateVersionCoreAsync(kind, reason), "Belge hazırlanıyor…"))
        {
            await Refresh();
            Views.DocumentPreviewWindow.Show(file!);
        }
    }

    private Task<Core.Application.Documents.DocumentFile> CreateVersionCoreAsync(DocumentKind kind, string? reason)
        => AppHost.Services.Documents.CreateVersionAsync(_id, kind, reason);

    private async Task OpenDocumentAsync(long docId)
    {
        Core.Application.Documents.DocumentFile? file = null;
        if (await RunAsync(async () => file = await AppHost.Services.Documents.OpenAsync(docId))) Views.DocumentPreviewWindow.Show(file!);
    }

    private async Task MovementActionAsync(string action, CashMovementDto m, bool expense)
    {
        if (action == "refund")
        {
            if (m.RefundableKurus <= 0) { Dialogs.Info("Bu hareketin iade edilebilir tutarı kalmadı."); return; }
            if (Dialogs.Show(new RefundDialogViewModel(m.Id, m.RefundableKurus, m.Method, m.Date, expense))) await Refresh("İade kaydedildi.");
        }
        else if (action == "correct")
        {
            if (m.Type == CashMovementType.Correction || m.IsCorrected) { Dialogs.Info("Bu kayıt zaten düzeltilmiş veya bir düzeltme kaydı."); return; }
            if (Dialogs.Show(new CorrectionDialogViewModel(m.Id, $"{Labels.Of(m.Type)} · {m.Date:dd.MM.yyyy} · {Labels.Of(m.Method)} · {Money.Format(m.AmountKurus)}")))
                await Refresh("Ters kayıt oluşturuldu. Gerekirse doğru kaydı yeni hareket olarak girin.");
        }
    }

    private async Task PartActionAsync(object? p)
    {
        switch (p)
        {
            case PartUsageDto u:
                if (u.ReturnableQuantity <= 0) { Dialogs.Info("Bu kullanımın tamamı stoğa geri alınmış."); return; }
                if (Dialogs.Show(new ReturnPartDialogViewModel(u))) await Refresh("Parça stoğa geri alındı.");
                break;
            case PartNeedDto n:
                if (Dialogs.Confirm($"\"{n.Description}\" ihtiyaç listesinden çıkarılsın mı?", "Parça ihtiyacı", "Çıkar", "Vazgeç")
                    && await RunAsync(() => AppHost.Services.Workflow.RemovePartNeedAsync(n.Id)))
                    await Refresh();
                break;
        }
    }
}
