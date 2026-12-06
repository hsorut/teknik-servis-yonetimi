using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Abstractions;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Services;

/// <summary>
/// Servis iş akışı. PRD §3.2 geçiş tablosu iş katmanında izin listesi olarak uygulanır; arayüz dışından çağrılsa da
/// aynı kontroller geçerlidir (§14.2). Durum değişikliği tek başına kasa hareketi oluşturmaz.
/// </summary>
public sealed class ServiceWorkflowService : AppServiceBase
{
    private readonly IImageStorage _images;

    public ServiceWorkflowService(AppContextServices ctx, IImageStorage images) : base(ctx)
    {
        _images = images;
    }

    // ───────────────────────── Yardımcılar ─────────────────────────

    private static async Task<ServiceRecord> LoadAsync(IAppDb db, long id, CancellationToken ct, bool withQuotes = false)
    {
        IQueryable<ServiceRecord> q = db.Services;
        if (withQuotes) q = q.Include(s => s.Quotes).ThenInclude(x => x.Decision);
        return await q.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Servis");
    }

    private void Transition(IAppDb db, ServiceRecord s, ServiceStatus to, string? reason, ServiceOutcome? outcome = null)
    {
        if (!ServiceStatusRules.CanTransition(s.Status, to))
            throw new BusinessRuleException($"\"{Labels.Of(s.Status)}\" durumundan \"{Labels.Of(to)}\" durumuna geçilemez.");
        AddEvent(db, s, to, reason, outcome);
    }

    private void AddEvent(IAppDb db, ServiceRecord s, ServiceStatus to, string? reason, ServiceOutcome? outcome = null)
    {
        var now = Clock.UtcNow;
        db.ServiceStatusEvents.Add(new ServiceStatusEvent
        {
            ServiceId = s.Id,
            FromStatus = s.Status,
            ToStatus = to,
            Outcome = outcome,
            Reason = Normalizers.Clean(reason),
            Actor = AppContextServices.Actor,
            OccurredUtc = now,
        });
        s.Status = to;
        s.UpdatedUtc = now;
    }

    private static void RequireOpen(ServiceRecord s)
    {
        if (s.Status == ServiceStatus.Cancelled) throw new BusinessRuleException("Servis iptal edilmiş; işlem yapılamaz.");
        if (s.Status == ServiceStatus.Delivered) throw new BusinessRuleException("Servis teslim edilmiş; kayıt değiştirilemez. Gerekirse garanti servisi veya bağlı düzeltme kaydı açın.");
    }

    private static Quote? LatestQuote(ServiceRecord s) => s.Quotes.OrderByDescending(q => q.Version).FirstOrDefault();

    private static bool HasValidApproval(ServiceRecord s) => LatestQuote(s)?.Decision?.Kind == QuoteDecisionKind.Approved;

    /// <summary>Onarım ve parça tüketimi izni (§3.3, §14.2). Onay gerekiyorsa geçerli onaylı teklif şarttır.</summary>
    private static void EnsureRepairAllowed(ServiceRecord s)
    {
        switch (s.ApprovalRequirement)
        {
            case ApprovalRequirement.Undecided:
                throw new BusinessRuleException("Onarım öncesinde bu servis için \"Onay gerekiyor\" veya \"Onay gerekmiyor\" kararını seçin.", "ApprovalRequirement", ErrorCodes.ApprovalRequired);
            case ApprovalRequirement.Required when !HasValidApproval(s):
                var latest = LatestQuote(s);
                var msg = latest is null
                    ? "Bu serviste fiyat onayı gerekiyor. Önce teklif oluşturup müşteri onayını kaydedin."
                    : latest.Decision?.Kind == QuoteDecisionKind.Rejected
                        ? "Güncel teklif reddedildi. Onarım yapılamaz; incelemeye dönüp yeni teklif açın veya tamirsiz iade seçin."
                        : $"Güncel teklif (sürüm {latest.Version}) henüz onaylanmadı. Onay kaydedilmeden onarım ve parça tüketimi yapılamaz.";
                throw new BusinessRuleException(msg, "Approval", ErrorCodes.ApprovalRequired);
        }
    }

    private static string RequireReason(string? reason, string label = "Gerekçe", string field = "Reason")
    {
        var r = Normalizers.Clean(reason);
        if (r is null) throw new BusinessRuleException($"{label} zorunludur.", field);
        if (r.Length > Limits.Note) throw new BusinessRuleException($"{label} en fazla {Limits.Note} karakter olabilir.", field);
        return r;
    }

    private void EnsureNotFuture(DateOnly date, string field, string label = "Tarih")
    {
        if (date > Clock.Today) throw new BusinessRuleException($"{label} gelecekte olamaz.", field);
        if (date.Year < 2000) throw new BusinessRuleException($"{label} geçersiz.", field);
    }

    // ───────────────────────── İnceleme ve onay kararı ─────────────────────────

    public Task StartInspectionAsync(long id, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct);
        if (s.Status == ServiceStatus.Inspecting) return; // tekrar komut: değişiklik yok
        Transition(db, s, ServiceStatus.Inspecting, "Teknik inceleme başlatıldı");
    }, ct);

    public Task SetInspectionNoteAsync(long id, string? note, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct);
        RequireOpen(s);
        var n = Normalizers.Clean(note);
        if (n is { Length: > Limits.Note }) throw new BusinessRuleException($"Teknik inceleme notu en fazla {Limits.Note} karakter olabilir.", "InspectionNote");
        s.InspectionNote = n;
        s.UpdatedUtc = Clock.UtcNow;
    }, ct);

    /// <summary>Onarım başlamadan önce "Onay gerekiyor / gerekmiyor" kararı (§3.3).</summary>
    public Task SetApprovalRequirementAsync(long id, ApprovalRequirement requirement, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct, withQuotes: true);
        RequireOpen(s);
        if (requirement == ApprovalRequirement.Undecided) throw new BusinessRuleException("Geçerli bir onay kararı seçin.");
        if (s.ApprovalRequirement == requirement) return;
        if (s.Status is not (ServiceStatus.Accepted or ServiceStatus.Inspecting))
            throw new BusinessRuleException("Onay kararı yalnızca onarım başlamadan önce (Kabul edildi / İnceleniyor) seçilebilir.");
        if (requirement == ApprovalRequirement.NotRequired && s.Quotes.Count > 0)
            throw new BusinessRuleException("Bu serviste teklif kaydı olduğu için onay gerekmiyor olarak değiştirilemez.");
        var old = s.ApprovalRequirement;
        s.ApprovalRequirement = requirement;
        s.UpdatedUtc = Clock.UtcNow;
        Audit(db, "Onay kararı", nameof(ServiceRecord), s.Id, summary: $"{Labels.Of(old)} → {Labels.Of(requirement)}");
    }, ct);

    /// <summary>Yeni teklif sürümü açar ve servisi "Onay bekliyor" durumuna alır. Önceki teklifler ve onaylar korunur.</summary>
    public Task<long> CreateQuoteAsync(long id, string? description, long priceKurus, string? note, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var v = new Validator();
        var desc = v.Required(description, "QuoteDescription", "İş açıklaması", Limits.Note);
        v.Money(priceKurus, "QuotePrice", "Teklif fiyatı", allowZero: true);
        var n = v.Optional(note, "QuoteNote", "Not", Limits.Note);
        v.ThrowIfAny();

        var s = await LoadAsync(db, id, ct, withQuotes: true);
        RequireOpen(s);
        if (s.Status is not (ServiceStatus.Inspecting or ServiceStatus.InRepair or ServiceStatus.AwaitingApproval))
            throw new BusinessRuleException("Teklif yalnızca İnceleniyor, Onarımda veya Onay bekliyor durumunda açılabilir.");
        if (s.ApprovalRequirement == ApprovalRequirement.NotRequired)
            throw new BusinessRuleException("Bu servis için \"Onay gerekmiyor\" seçilmiş; teklif onayı akışı kullanılmaz.");

        var now = Clock.UtcNow;
        var version = (s.Quotes.Count == 0 ? 0 : s.Quotes.Max(q => q.Version)) + 1;
        var quote = new Quote { ServiceId = s.Id, Version = version, Description = desc, PriceKurus = priceKurus, Note = n, CreatedUtc = now };
        db.Quotes.Add(quote);
        s.ApprovalRequirement = ApprovalRequirement.Required;
        if (s.Status != ServiceStatus.AwaitingApproval)
            Transition(db, s, ServiceStatus.AwaitingApproval, $"Teklif sürüm {version}: {Money.Format(priceKurus)}");
        else
            s.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return quote.Id;
    }, ct);

    /// <summary>Müşteri yanıtı elle girilir: onay/ret, tarih, iletişim kanalı, not.</summary>
    public Task RecordQuoteDecisionAsync(long quoteId, QuoteDecisionKind kind, DateOnly date, ContactChannel channel, string? note, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var quote = await db.Quotes.Include(q => q.Decision).FirstOrDefaultAsync(q => q.Id == quoteId, ct) ?? throw new NotFoundException("Teklif");
            var s = await LoadAsync(db, quote.ServiceId, ct, withQuotes: true);
            RequireOpen(s);
            if (quote.Decision is not null) throw new BusinessRuleException("Bu teklif için karar zaten kaydedilmiş. Geçmiş teklif ve karar değiştirilemez.");
            if (LatestQuote(s)!.Id != quote.Id) throw new BusinessRuleException("Yalnızca güncel teklif sürümü için karar girilebilir.");
            if (s.Status != ServiceStatus.AwaitingApproval) throw new BusinessRuleException("Karar yalnızca \"Onay bekliyor\" durumunda girilebilir.");
            if (!Enum.IsDefined(kind)) throw new BusinessRuleException("Karar seçilmelidir.", "DecisionKind");
            if (!Enum.IsDefined(channel)) throw new BusinessRuleException("İletişim kanalı seçilmelidir.", "Channel");
            EnsureNotFuture(date, "DecisionDate", "Karar tarihi");
            if (date < s.AcceptedDate) throw new BusinessRuleException("Karar tarihi kabul tarihinden önce olamaz.", "DecisionDate");
            var n = Normalizers.Clean(note);
            if (n is { Length: > Limits.Note }) throw new BusinessRuleException($"Not en fazla {Limits.Note} karakter olabilir.", "DecisionNote");
            db.QuoteDecisions.Add(new QuoteDecision
            {
                QuoteId = quote.Id,
                Kind = kind,
                DecisionDate = date,
                Channel = channel,
                Note = n,
                RecordedUtc = Clock.UtcNow,
            });
            s.UpdatedUtc = Clock.UtcNow;
            Audit(db, "Teklif kararı", nameof(Quote), quote.Id, summary: $"Sürüm {quote.Version}: {Labels.Of(kind)} ({Labels.Of(channel)})");
        }, ct);

    // ───────────────────────── Onarım akışı ─────────────────────────

    /// <summary>Onarıma başla / onarıma dön. Onay kuralı iş katmanında zorunlu (K27).</summary>
    public Task StartRepairAsync(long id, string? reason = null, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct, withQuotes: true);
        RequireOpen(s);
        if (s.Status == ServiceStatus.InRepair) return;
        if (s.Status == ServiceStatus.AtExternalService)
            throw new BusinessRuleException("Cihaz dış serviste. Önce dış servisten dönüşü kaydedin.");
        string? r = null;
        if (s.Status == ServiceStatus.ReadyForDelivery)
        {
            r = RequireReason(reason, "Onarıma dönüş gerekçesi");
            s.Outcome = null;
        }
        if (!ServiceStatusRules.CanTransition(s.Status, ServiceStatus.InRepair))
            throw new BusinessRuleException($"\"{Labels.Of(s.Status)}\" durumundan onarıma geçilemez.");
        EnsureRepairAllowed(s);
        Transition(db, s, ServiceStatus.InRepair, r ?? Normalizers.Clean(reason));
    }, ct);

    /// <summary>Onay bekliyor / dış servis sonrası incelemeye dönüş.</summary>
    public Task BackToInspectionAsync(long id, string? reason, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct);
        RequireOpen(s);
        if (s.Status == ServiceStatus.AtExternalService)
            throw new BusinessRuleException("Cihaz dış serviste. Dış servisten dönüşü kaydederek incelemeye alın.");
        Transition(db, s, ServiceStatus.Inspecting, reason);
    }, ct);

    public Task WaitForPartsAsync(long id, string? note, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct, withQuotes: true);
        RequireOpen(s);
        if (s.Status == ServiceStatus.AwaitingParts) return;
        if (s.Status == ServiceStatus.AtExternalService)
            throw new BusinessRuleException("Cihaz dış serviste. Dış servisten dönüşü kaydederek parça bekleme durumuna alın.");
        Transition(db, s, ServiceStatus.AwaitingParts, note);
    }, ct);

    /// <summary>Dış servise sevk: firma, amaç ve gönderim tarihi. Tanılama sevki onarım onayı yerine geçmez.</summary>
    public Task SendToExternalAsync(long id, string? company, ExternalServicePurpose purpose, DateOnly sentDate, string? note, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var v = new Validator();
            var comp = v.Required(company, "ExternalCompany", "Dış servis firması", Limits.Carrier);
            if (!Enum.IsDefined(purpose)) v.Add("ExternalPurpose", "Sevk amacı seçilmelidir.");
            var n = v.Optional(note, "ExternalNote", "Not", Limits.Note);
            if (sentDate > Clock.Today) v.Add("ExternalSentDate", "Gönderim tarihi gelecekte olamaz.");
            v.ThrowIfAny();

            var s = await LoadAsync(db, id, ct, withQuotes: true);
            RequireOpen(s);
            if (!ServiceStatusRules.CanTransition(s.Status, ServiceStatus.AtExternalService))
                throw new BusinessRuleException($"\"{Labels.Of(s.Status)}\" durumundan dış servise sevk edilemez.");
            if (purpose == ExternalServicePurpose.Repair) EnsureRepairAllowed(s);
            if (sentDate < s.AcceptedDate) throw new BusinessRuleException("Gönderim tarihi kabul tarihinden önce olamaz.", "ExternalSentDate");
            db.ExternalServiceVisits.Add(new ExternalServiceVisit
            {
                ServiceId = s.Id,
                Company = comp,
                Purpose = purpose,
                SentDate = sentDate,
                Note = n,
                CreatedUtc = Clock.UtcNow,
            });
            Transition(db, s, ServiceStatus.AtExternalService, $"{comp} – {Labels.Of(purpose)}");
        }, ct);

    /// <summary>Dış servisten dönüş: dönüş tarihi ve işlem notu kaydedilir; inceleme/onarım/parça bekleme durumuna geçer.</summary>
    public Task ReturnFromExternalAsync(long id, DateOnly returnDate, string? returnNote, ServiceStatus next, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var s = await LoadAsync(db, id, ct, withQuotes: true);
            RequireOpen(s);
            if (s.Status != ServiceStatus.AtExternalService) throw new BusinessRuleException("Servis dış serviste değil.");
            if (next is not (ServiceStatus.Inspecting or ServiceStatus.InRepair or ServiceStatus.AwaitingParts))
                throw new BusinessRuleException("Dış servis dönüşünde İnceleniyor, Onarımda veya Parça bekliyor seçilebilir. Teslime hazır için tamamlama formunu kullanın.");
            var visit = await CloseExternalVisitAsync(db, s, returnDate, returnNote, ct);
            if (next is ServiceStatus.InRepair or ServiceStatus.AwaitingParts) EnsureRepairAllowed(s);
            Transition(db, s, next, $"Dış servisten dönüş ({visit.Company})");
        }, ct);

    private async Task<ExternalServiceVisit> CloseExternalVisitAsync(IAppDb db, ServiceRecord s, DateOnly? returnDate, string? returnNote, CancellationToken ct)
    {
        if (returnDate is null) throw new BusinessRuleException("Dış servisten dönüş tarihi zorunludur.", "ExternalReturnDate");
        var note = RequireReason(returnNote, "Dış servis işlem notu", "ExternalReturnNote");
        EnsureNotFuture(returnDate.Value, "ExternalReturnDate", "Dönüş tarihi");
        var visit = await db.ExternalServiceVisits.Where(x => x.ServiceId == s.Id && x.ReturnedDate == null)
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct)
            ?? throw new BusinessRuleException("Açık dış servis kaydı bulunamadı.");
        if (returnDate.Value < visit.SentDate) throw new BusinessRuleException("Dönüş tarihi gönderim tarihinden önce olamaz.", "ExternalReturnDate");
        visit.ReturnedDate = returnDate;
        visit.ReturnNote = note;
        return visit;
    }

    /// <summary>
    /// Teslime hazırla: sonuç, teknik özet ve kesin ücret zorunlu. Teklif bedeli otomatik kesin ücret sayılmaz (§3.3).
    /// Kesin bedel onaylı üst sınırı aşamaz; daha düşükse gerekçe yazılır.
    /// </summary>
    public Task CompleteAsync(long id, CompleteServiceInput input, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct, withQuotes: true);
        RequireOpen(s);
        if (!ServiceStatusRules.CanTransition(s.Status, ServiceStatus.ReadyForDelivery))
            throw new BusinessRuleException($"\"{Labels.Of(s.Status)}\" durumundan teslime hazır durumuna geçilemez.");
        if (!Enum.IsDefined(input.Outcome)) throw new BusinessRuleException("Sonuç seçilmelidir.", "Outcome");
        if (!ServiceStatusRules.IsOutcomeAllowedFrom(s.Status, input.Outcome))
            throw new BusinessRuleException($"\"{Labels.Of(s.Status)}\" durumundan yalnızca \"Tamirsiz iade\" sonucuyla teslime hazırlanabilir.", "Outcome");

        var v = new Validator();
        var summary = v.Required(input.TechnicalSummary, "TechnicalSummary", "İşlem/teknik özet", Limits.Note);
        var price = v.RequiredMoney(input.FinalPriceKurus, "FinalPrice", "Kesin ücret", allowZero: true);
        string? unrepairedReason = null, reductionReason = null;
        if (input.Outcome == ServiceOutcome.ReturnedUnrepaired)
            unrepairedReason = v.Required(input.UnrepairedReason, "UnrepairedReason", "Tamirsiz iade gerekçesi", Limits.Note);
        v.ThrowIfAny();

        if (input.Outcome != ServiceOutcome.ReturnedUnrepaired)
        {
            EnsureRepairAllowed(s);
            if (s.ApprovalRequirement == ApprovalRequirement.Required)
            {
                var approved = LatestQuote(s)!.PriceKurus;
                if (price > approved)
                    throw new BusinessRuleException($"Kesin ücret onaylı üst sınırı ({Money.Format(approved)}) aşamaz. Daha yüksek bedel için yeni teklif sürümü açıp onay alın.", "FinalPrice");
                if (price < approved)
                {
                    reductionReason = Normalizers.Clean(input.PriceReductionReason);
                    if (reductionReason is null)
                        throw new BusinessRuleException($"Kesin ücret onaylı tutardan ({Money.Format(approved)}) düşük; fark için gerekçe yazın.", "PriceReductionReason");
                    if (reductionReason.Length > Limits.Note)
                        throw new BusinessRuleException($"Gerekçe en fazla {Limits.Note} karakter olabilir.", "PriceReductionReason");
                }
            }
        }

        if (s.Status == ServiceStatus.AtExternalService)
            await CloseExternalVisitAsync(db, s, input.ExternalReturnDate, input.ExternalReturnNote, ct);

        s.Outcome = input.Outcome;
        s.TechnicalSummary = summary;
        s.FinalPriceKurus = price;
        s.UnrepairedReason = unrepairedReason;
        s.PriceReductionReason = reductionReason;
        Transition(db, s, ServiceStatus.ReadyForDelivery,
            $"{Labels.Of(input.Outcome)} – kesin ücret {Money.Format(price)}" + (unrepairedReason is null ? "" : $" – {unrepairedReason}"),
            input.Outcome);
    }, ct);

    // ───────────────────────── Çıkış: teslim ve kargo ─────────────────────────

    private static async Task EnsureSettledAsync(IAppDb db, ServiceRecord s, CancellationToken ct)
    {
        if (s.FinalPriceKurus is null)
            throw new BusinessRuleException("Kesin ücret girilmeden cihaz çıkışı yapılamaz.", "FinalPrice", ErrorCodes.PaymentNotSettled);
        var net = await CashLedger.ServiceNetCollectedAsync(db, s.Id, ct);
        var balance = new ServiceBalance(s.FinalPriceKurus, net);
        if (!balance.IsSettled)
        {
            var msg = balance.RemainingKurus > 0
                ? $"Kalan borç {Money.Format(balance.RemainingKurus!.Value)}. Net tahsilat kesin ücrete eşit olmadan cihaz çıkışı yapılamaz."
                : $"Fazla tahsilat {Money.Format(balance.OverpaidKurus!.Value)}. Fazla tutar ilgili tahsilata bağlı iade edilmeden cihaz çıkışı yapılamaz.";
            throw new BusinessRuleException(msg, "Payment", ErrorCodes.PaymentNotSettled);
        }
    }

    private static async Task ApplyReturnedAccessoriesAsync(IAppDb db, ServiceRecord s, IReadOnlyList<ReturnedAccessoryInput> items, CancellationToken ct)
    {
        if (items.Count == 0) return;
        var accessories = await db.ServiceAccessories.Where(a => a.ServiceId == s.Id).ToListAsync(ct);
        foreach (var item in items)
        {
            var a = accessories.FirstOrDefault(x => x.Id == item.AccessoryId) ?? throw new NotFoundException("Aksesuar");
            if (item.ReturnedQuantity < 0 || item.ReturnedQuantity > a.Quantity)
                throw new BusinessRuleException($"\"{a.Name}\" için geri verilen adet 0 ile {a.Quantity} arasında olmalıdır.", "ReturnedAccessories");
            a.ReturnedQuantity = item.ReturnedQuantity;
        }
    }

    /// <summary>Elden teslim: teslim alan adı, tarih ve saat; ödeme kuralı yönetici için de geçerli (§3.4). İkinci komut reddedilir (K30).</summary>
    public Task DeliverInPersonAsync(long id, DeliverInPersonInput input, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct);
        if (s.Status == ServiceStatus.Delivered)
            throw new BusinessRuleException("Bu servis zaten teslim edildi.", code: ErrorCodes.AlreadyProcessed);
        RequireOpen(s);
        if (s.Status != ServiceStatus.ReadyForDelivery)
            throw new BusinessRuleException("Elden teslim yalnızca \"Teslime hazır\" durumundaki servis için yapılabilir.");

        var v = new Validator();
        var receiver = v.Required(input.ReceiverName, "ReceiverName", "Teslim alan adı", Limits.Name);
        var deliveredUtc = Clock.LocalToUtc(input.Date, input.Time);
        if (deliveredUtc > Clock.UtcNow.AddMinutes(5)) v.Add("DeliveredAt", "Teslim tarihi/saati gelecekte olamaz.");
        if (input.Date < s.AcceptedDate) v.Add("DeliveredAt", "Teslim tarihi kabul tarihinden önce olamaz.");
        v.ThrowIfAny();

        await EnsureSettledAsync(db, s, ct);
        await ApplyReturnedAccessoriesAsync(db, s, input.ReturnedAccessories, ct);

        s.DeliveryMethod = DeliveryMethod.InPerson;
        s.DeliveredToName = receiver;
        s.DeliveredAtUtc = deliveredUtc;
        s.ClosedUtc = deliveredUtc;
        s.ClosedDate = input.Date;
        Transition(db, s, ServiceStatus.Delivered, $"Elden teslim – teslim alan: {receiver}");
    }, ct);

    /// <summary>Müşteriye kargoya verme: firma, takip no, çıkış tarihi ve adres. Ödeme kuralı geçerli (K16).</summary>
    public Task ShipAsync(long id, ShipInput input, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct);
        if (s.Status == ServiceStatus.Shipped)
            throw new BusinessRuleException("Bu servis zaten kargoya verildi.", code: ErrorCodes.AlreadyProcessed);
        RequireOpen(s);
        if (s.Status != ServiceStatus.ReadyForDelivery)
            throw new BusinessRuleException("Kargoya verme yalnızca \"Teslime hazır\" durumundaki servis için yapılabilir.");

        var v = new Validator();
        var carrier = v.Required(input.Carrier, "Carrier", "Kargo firması", Limits.Carrier);
        var tracking = v.Required(input.TrackingNumber, "TrackingNumber", "Takip no", Limits.Tracking);
        var address = v.Required(input.RecipientAddress, "RecipientAddress", "Alıcı adresi", 500);
        if (input.ShippedDate > Clock.Today) v.Add("ShippedDate", "Çıkış tarihi gelecekte olamaz.");
        if (input.ShippedDate < s.AcceptedDate) v.Add("ShippedDate", "Çıkış tarihi kabul tarihinden önce olamaz.");
        v.ThrowIfAny();

        await EnsureSettledAsync(db, s, ct);
        await ApplyReturnedAccessoriesAsync(db, s, input.ReturnedAccessories, ct);

        var now = Clock.UtcNow;
        var shippedUtc = input.ShippedDate == Clock.Today ? now : Clock.LocalToUtc(input.ShippedDate, new TimeOnly(12, 0));
        db.Shipments.Add(new Shipment
        {
            ServiceId = s.Id,
            Direction = ShipmentDirection.Outbound,
            Carrier = carrier,
            TrackingNumber = tracking,
            RecipientAddress = address,
            ShippedDate = input.ShippedDate,
            ShippedUtc = shippedUtc,
            CreatedUtc = now,
        });
        var customer = await db.Customers.FirstAsync(c => c.Id == s.CustomerId, ct);
        if (string.IsNullOrWhiteSpace(customer.Address))
        {
            customer.Address = address;
            customer.UpdatedUtc = now;
        }
        s.DeliveryMethod = DeliveryMethod.Cargo;
        s.ClosedUtc = shippedUtc;
        s.ClosedDate = input.ShippedDate;
        Transition(db, s, ServiceStatus.Shipped, $"Kargoya verildi – {carrier} {tracking}");
    }, ct);

    /// <summary>Kargoda alıcı teslim teyidi (sonradan ayrı kaydedilir).</summary>
    public Task ConfirmShipmentDeliveredAsync(long id, DateOnly confirmedDate, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct);
        if (s.Status == ServiceStatus.Delivered) throw new BusinessRuleException("Teslim teyidi zaten kaydedildi.", code: ErrorCodes.AlreadyProcessed);
        if (s.Status != ServiceStatus.Shipped) throw new BusinessRuleException("Teslim teyidi yalnızca kargoya verilmiş servis için girilebilir.");
        EnsureNotFuture(confirmedDate, "ConfirmedDate", "Teslim teyit tarihi");
        var shipment = await db.Shipments.Where(x => x.ServiceId == s.Id && x.Direction == ShipmentDirection.Outbound && x.ReturnedUtc == null)
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (shipment is not null)
        {
            if (shipment.ShippedDate is { } sd && confirmedDate < sd)
                throw new BusinessRuleException("Teslim teyit tarihi kargo çıkış tarihinden önce olamaz.", "ConfirmedDate");
            shipment.DeliveryConfirmedDate = confirmedDate;
            shipment.DeliveryConfirmedUtc = Clock.UtcNow;
        }
        Transition(db, s, ServiceStatus.Delivered, $"Kargo alıcıya teslim edildi ({confirmedDate:dd.MM.yyyy})");
    }, ct);

    /// <summary>İade kargo: gerekçeyle teslime hazır durumuna dön.</summary>
    public Task ShipmentReturnedAsync(long id, string? reason, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct);
        if (s.Status != ServiceStatus.Shipped) throw new BusinessRuleException("Yalnızca kargoya verilmiş servis için iade kargo kaydedilebilir.");
        var r = RequireReason(reason, "İade kargo gerekçesi");
        var shipment = await db.Shipments.Where(x => x.ServiceId == s.Id && x.Direction == ShipmentDirection.Outbound && x.ReturnedUtc == null)
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (shipment is not null)
        {
            shipment.ReturnReason = r;
            shipment.ReturnedUtc = Clock.UtcNow;
        }
        s.ClosedUtc = null;
        s.ClosedDate = null;
        s.DeliveryMethod = null;
        Transition(db, s, ServiceStatus.ReadyForDelivery, "İade kargo: " + r);
    }, ct);

    /// <summary>
    /// Hatalı açılan, cihaz çıkışı yapılmamış servisin iptali. Aktif tahsilat veya stok çıkışı varsa önce ters hareketler kaydedilmelidir.
    /// </summary>
    public Task CancelAsync(long id, string? reason, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct);
        if (s.Status == ServiceStatus.Cancelled) throw new BusinessRuleException("Servis zaten iptal edilmiş.", code: ErrorCodes.AlreadyProcessed);
        if (!ServiceStatusRules.CanCancel(s.Status))
            throw new BusinessRuleException("Cihaz çıkışı yapılmış servis iptal edilemez. Cihaz tamir edilmeden geri verildiyse \"Tamirsiz iade\" kullanın.");
        var r = RequireReason(reason, "İptal gerekçesi");
        var net = await CashLedger.ServiceNetCollectedAsync(db, s.Id, ct);
        if (net != 0)
            throw new BusinessRuleException($"Serviste {Money.Format(net)} net tahsilat var. İptal için önce tahsilatı iade edin veya ters kayıtla düzeltin.");
        var netParts = await db.StockMovements.Where(m => m.ServiceId == s.Id && (m.Type == StockMovementType.ServiceUse || m.Type == StockMovementType.PhysicalReturn))
            .SumAsync(m => (int?)m.QuantityDelta, ct) ?? 0;
        if (netParts != 0)
            throw new BusinessRuleException($"Serviste stoktan düşülmüş {-netParts} adet parça var. İptal için önce parçaları stoğa geri dönüş olarak kaydedin.");
        s.CancelReason = r;
        s.CancelledUtc = Clock.UtcNow;
        AddEvent(db, s, ServiceStatus.Cancelled, "İptal: " + r);
    }, ct);

    // ───────────────────────── Parçalar ─────────────────────────

    public Task<long> AddPartNeedAsync(long id, long? stockItemId, string? description, int quantity, string? note, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var s = await LoadAsync(db, id, ct);
            RequireOpen(s);
            var v = new Validator();
            v.Quantity(quantity, "NeedQuantity", "Adet");
            var n = v.Optional(note, "NeedNote", "Not", Limits.Note);
            string desc;
            if (stockItemId is { } sid)
            {
                var item = await db.StockItems.FirstOrDefaultAsync(i => i.Id == sid, ct) ?? throw new NotFoundException("Stok kartı");
                desc = Normalizers.Clean(description) ?? $"{item.Sku} – {item.Name}";
            }
            else
            {
                desc = v.Required(description, "NeedDescription", "Parça açıklaması", Limits.Short);
            }
            v.ThrowIfAny();
            var need = new ServicePartNeed { ServiceId = s.Id, StockItemId = stockItemId, Description = desc, Quantity = quantity, Note = n, CreatedUtc = Clock.UtcNow };
            db.ServicePartNeeds.Add(need);
            await db.SaveChangesAsync(ct);
            return need.Id;
        }, ct);

    public Task RemovePartNeedAsync(long needId, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var need = await db.ServicePartNeeds.FirstOrDefaultAsync(n => n.Id == needId, ct) ?? throw new NotFoundException("Parça ihtiyacı");
        db.ServicePartNeeds.Remove(need);
    }, ct);

    /// <summary>
    /// Serviste parça kullanımı: onay kuralı ve mevcut stok doğrulanır, stoktan düşer. Kasaya yeni gider yazmaz (§14.3).
    /// </summary>
    public Task<long> ConsumePartAsync(long id, long stockItemId, int quantity, DateOnly date, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            if (string.IsNullOrWhiteSpace(commandKey)) throw new ArgumentException("Komut anahtarı gerekli.", nameof(commandKey));
            var existing = await db.StockMovements.FirstOrDefaultAsync(m => m.CommandKey == commandKey, ct);
            if (existing is not null) return existing.Id;

            var s = await LoadAsync(db, id, ct, withQuotes: true);
            RequireOpen(s);
            EnsureRepairAllowed(s);
            if (s.Status is not (ServiceStatus.InRepair or ServiceStatus.AwaitingParts or ServiceStatus.AtExternalService))
                throw new BusinessRuleException("Parça tüketimi yalnızca onarım sürerken (Onarımda, Parça bekliyor, Dış serviste) kaydedilebilir.");
            var v = new Validator();
            v.Quantity(quantity, "PartQuantity", "Adet");
            v.ThrowIfAny();
            EnsureNotFuture(date, "PartDate");

            var item = await db.StockItems.FirstOrDefaultAsync(i => i.Id == stockItemId, ct) ?? throw new NotFoundException("Stok kartı");
            if (!item.IsActive) throw new BusinessRuleException("Arşivlenmiş stok kartından kullanım yapılamaz.");
            var m = StockLedger.ApplyOut(db, item, StockMovementType.ServiceUse, quantity, date, Clock.UtcNow,
                new StockLinks(ServiceId: s.Id), $"Servis {s.ServiceNumber}", commandKey);
            s.UpdatedUtc = Clock.UtcNow;
            await db.SaveChangesAsync(ct);
            return m.Id;
        }, ct);

    /// <summary>Kullanılmamış parçanın fiziksel geri dönüşü: asıl çıkışa ve o çıkıştaki maliyete bağlanır.</summary>
    public Task<long> ReturnPartAsync(long usageMovementId, int quantity, DateOnly date, string? reason, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var existing = await db.StockMovements.FirstOrDefaultAsync(m => m.CommandKey == commandKey, ct);
            if (existing is not null) return existing.Id;
            var source = await db.StockMovements.FirstOrDefaultAsync(m => m.Id == usageMovementId, ct) ?? throw new NotFoundException("Parça kullanım hareketi");
            if (source.Type != StockMovementType.ServiceUse || source.ServiceId is null)
                throw new BusinessRuleException("Yalnızca serviste kullanım hareketi geri alınabilir.");
            EnsureNotFuture(date, "ReturnDate");
            if (date < source.BusinessDate) throw new BusinessRuleException("Geri dönüş tarihi kullanım tarihinden önce olamaz.", "ReturnDate");
            var item = await db.StockItems.FirstAsync(i => i.Id == source.StockItemId, ct);
            var r = Normalizers.Clean(reason) ?? "Kullanılmamış parça stoğa döndü";
            var m = await StockLedger.ApplyReturnAsync(db, item, source, quantity, date, Clock.UtcNow,
                new StockLinks(ServiceId: source.ServiceId), r, commandKey, ct);
            await db.SaveChangesAsync(ct);
            return m.Id;
        }, ct);

    // ───────────────────────── Fotoğraf ve kabul bilgisi ─────────────────────────

    public async Task AddPhotosAsync(long id, IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        if (paths.Count == 0) return;
        var current = await ReadAsync(db => db.ServicePhotos.CountAsync(p => p.ServiceId == id, ct), ct);
        if (current + paths.Count > Limits.MaxPhotosPerService)
            throw new BusinessRuleException($"Servis başına en çok {Limits.MaxPhotosPerService} fotoğraf eklenebilir. Bu serviste {current} fotoğraf var.", "Photos");
        var stored = new List<StoredFile>();
        try
        {
            foreach (var p in paths) stored.Add(await _images.ImportPhotoAsync(p, ct));
            await WriteAsync(async db =>
            {
                var s = await LoadAsync(db, id, ct);
                var count = await db.ServicePhotos.CountAsync(p => p.ServiceId == id, ct);
                if (count + stored.Count > Limits.MaxPhotosPerService)
                    throw new BusinessRuleException($"Servis başına en çok {Limits.MaxPhotosPerService} fotoğraf eklenebilir.", "Photos");
                var now = Clock.UtcNow;
                foreach (var f in stored)
                    db.ServicePhotos.Add(new ServicePhoto
                    {
                        ServiceId = s.Id,
                        FileId = f.FileId,
                        RelativePath = f.RelativePath,
                        ThumbnailRelativePath = f.ThumbnailRelativePath ?? f.RelativePath,
                        MimeType = f.MimeType,
                        ByteLength = f.ByteLength,
                        Sha256 = f.Sha256,
                        OriginalName = f.OriginalName,
                        AddedUtc = now,
                    });
            }, ct);
        }
        catch
        {
            foreach (var f in stored) _images.DeleteQuietly(f);
            throw;
        }
    }

    /// <summary>Kabul bilgisinin düzeltilmesi (cihaz çıkışından önce). Düzeltme sonrası yeni kabul fişi sürümü oluşturulabilir.</summary>
    public Task CorrectIntakeAsync(long id, IntakeCorrectionInput input, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await LoadAsync(db, id, ct);
        RequireOpen(s);
        if (ServiceStatusRules.HasExited(s.Status)) throw new BusinessRuleException("Cihaz çıkışı yapılmış serviste kabul bilgisi düzeltilemez.");
        var v = new Validator();
        var complaint = v.Required(input.Complaint, "Complaint", "Şikâyet", Limits.Note);
        var damageNote = v.Optional(input.DamageNote, "DamageNote", "Hasar açıklaması", Limits.Note);
        if (!Enum.IsDefined(input.DamageState)) v.Add("DamageState", "Fiziksel durum seçimi geçersiz.");
        if (input.DamageState == PresenceState.Present && damageNote is null) v.Add("DamageNote", "Fiziksel hasar açıklaması zorunludur.");
        var accessories = ServiceIntakeService.ValidateAccessories(v, input.AccessoryState, input.Accessories);
        var reason = v.Required(input.Reason, "CorrectionReason", "Düzeltme gerekçesi", Limits.Note);
        v.ThrowIfAny();

        s.Complaint = complaint;
        s.DamageState = input.DamageState;
        s.DamageNote = input.DamageState == PresenceState.Present ? damageNote : null;
        s.AccessoryState = input.AccessoryState;
        var old = await db.ServiceAccessories.Where(a => a.ServiceId == s.Id).ToListAsync(ct);
        db.ServiceAccessories.RemoveRange(old);
        foreach (var a in accessories)
            db.ServiceAccessories.Add(new ServiceAccessory { ServiceId = s.Id, Name = a.Name!, Quantity = a.Quantity, Note = Normalizers.Clean(a.Note) });
        s.UpdatedUtc = Clock.UtcNow;
        Audit(db, "Kabul bilgisi düzeltildi", nameof(ServiceRecord), s.Id, reason);
    }, ct);
}
