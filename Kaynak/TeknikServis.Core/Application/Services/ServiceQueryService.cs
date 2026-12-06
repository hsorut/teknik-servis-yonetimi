using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Services;

/// <summary>Servis listesi, arama ve detay sorguları (PRD §2, §13.2).</summary>
public sealed class ServiceQueryService : AppServiceBase
{
    public const int PageSize = 50;

    public ServiceQueryService(AppContextServices ctx) : base(ctx) { }

    internal static IQueryable<ServiceRecord> ApplyFilter(IQueryable<ServiceRecord> q, ServiceFilter f)
    {
        if (f.Status is { } st) q = q.Where(s => s.Status == st);
        if (f.OpenOnly) q = q.Where(s => s.Status != ServiceStatus.Delivered && s.Status != ServiceStatus.Cancelled);
        if (f.DeviceType is { } dt) q = q.Where(s => s.Device.Type == dt);
        if (f.From is { } from) q = q.Where(s => s.AcceptedDate >= from);
        if (f.To is { } to) q = q.Where(s => s.AcceptedDate <= to);
        if (f.WarrantyOnly) q = q.Where(s => s.IsWarrantyReturn);

        if (!string.IsNullOrWhiteSpace(f.Text))
        {
            var raw = f.Text.Trim();
            var upper = raw.ToUpperInvariant();
            // Tam servis numarası: benzersiz indeks üzerinden eşitlik araması (PRD §9.3)
            if (System.Text.RegularExpressions.Regex.IsMatch(upper, @"^SRV-\d{4}-\d{6}$"))
                return q.Where(s => s.ServiceNumber == upper);
            var key = Normalizers.SearchKey(raw);
            var digits = Normalizers.DigitsOnly(raw);
            var phoneKey = digits.Length >= 3 ? Normalizers.PhoneKeyFromDigits(digits) : null;
            var serialKey = Normalizers.SerialKey(raw) ?? "";
            var imeiKey = digits.Length >= 3 && digits.Length == raw.Count(c => !char.IsWhiteSpace(c)) ? digits : null;
            q = q.Where(s =>
                s.ServiceNumber.Contains(upper)
                || (s.LegacyNumber != null && s.LegacyNumber.ToUpper().Contains(upper))
                || s.Customer.NameKey.Contains(key)
                || (phoneKey != null && s.Customer.PhoneKey != null && s.Customer.PhoneKey.Contains(phoneKey))
                || s.Device.SearchKey.Contains(key)
                || (s.Device.SerialKey != null && s.Device.SerialKey.Contains(serialKey))
                || (imeiKey != null && s.Device.Imei != null && s.Device.Imei.Contains(imeiKey))
                || s.Shipments.Any(sh => sh.TrackingNumber != null && sh.TrackingNumber.ToUpper().Contains(upper)));
        }
        return q;
    }

    private static IQueryable<ServiceListItem> Project(IQueryable<ServiceRecord> q)
        => q.Select(s => new ServiceListItem(
            s.Id, s.ServiceNumber, s.LegacyNumber, s.AcceptedDate, s.ClosedDate,
            s.Customer.Name, s.Customer.Phone,
            s.Device.Type, s.Device.Brand, s.Device.Model, s.Device.SerialNumber, s.Device.Imei,
            s.Status, s.Outcome, s.FinalPriceKurus,
            s.CashMovements.Where(m => m.Flow == CashFlow.Income).Sum(m => (long?)(m.Sign * m.AmountKurus)) ?? 0L,
            s.IsWarrantyReturn, s.IsHistorical));

    private static IQueryable<ServiceRecord> ApplySort(IQueryable<ServiceRecord> q, ServiceFilter f)
    {
        var d = f.Descending;
        return f.Sort switch
        {
            ServiceSort.ServiceNumber => d ? q.OrderByDescending(s => s.ServiceNumber).ThenByDescending(s => s.Id) : q.OrderBy(s => s.ServiceNumber).ThenBy(s => s.Id),
            ServiceSort.Customer => d ? q.OrderByDescending(s => s.Customer.NameKey).ThenByDescending(s => s.Id) : q.OrderBy(s => s.Customer.NameKey).ThenBy(s => s.Id),
            ServiceSort.Status => d ? q.OrderByDescending(s => s.Status).ThenByDescending(s => s.Id) : q.OrderBy(s => s.Status).ThenBy(s => s.Id),
            ServiceSort.FinalPrice => d ? q.OrderByDescending(s => s.FinalPriceKurus).ThenByDescending(s => s.Id) : q.OrderBy(s => s.FinalPriceKurus).ThenBy(s => s.Id),
            ServiceSort.Remaining => d
                ? q.OrderByDescending(s => s.FinalPriceKurus - (s.CashMovements.Where(m => m.Flow == CashFlow.Income).Sum(m => (long?)(m.Sign * m.AmountKurus)) ?? 0L)).ThenByDescending(s => s.Id)
                : q.OrderBy(s => s.FinalPriceKurus - (s.CashMovements.Where(m => m.Flow == CashFlow.Income).Sum(m => (long?)(m.Sign * m.AmountKurus)) ?? 0L)).ThenBy(s => s.Id),
            ServiceSort.ClosedDate => d ? q.OrderByDescending(s => s.ClosedDate).ThenByDescending(s => s.Id) : q.OrderBy(s => s.ClosedDate).ThenBy(s => s.Id),
            _ => d ? q.OrderByDescending(s => s.AcceptedUtc).ThenByDescending(s => s.Id) : q.OrderBy(s => s.AcceptedUtc).ThenBy(s => s.Id),
        };
    }

    public Task<PagedResult<ServiceListItem>> SearchAsync(ServiceFilter filter, int page, CancellationToken ct = default)
        => ReadAsync(async db =>
        {
            var q = ApplyFilter(db.Services.AsQueryable(), filter);
            var total = await q.CountAsync(ct);
            page = Math.Max(1, page);
            var items = await Project(ApplySort(q, filter).Skip((page - 1) * PageSize).Take(PageSize)).ToListAsync(ct);
            return new PagedResult<ServiceListItem>(items, page, PageSize, total);
        }, ct);

    /// <summary>Filtrenin tüm satırları (Excel aktarımı için; ekrandaki filtre aynen uygulanır).</summary>
    public Task<IReadOnlyList<ServiceListItem>> ListAllAsync(ServiceFilter filter, CancellationToken ct = default)
        => ReadAsync<IReadOnlyList<ServiceListItem>>(async db =>
            await Project(ApplySort(ApplyFilter(db.Services.AsQueryable(), filter), filter)).ToListAsync(ct), ct);

    /// <summary>Servis numarasıyla tam eşleşme (indeksli arama).</summary>
    public Task<long?> FindIdByNumberAsync(string number, CancellationToken ct = default)
        => ReadAsync(async db =>
        {
            var n = number.Trim().ToUpperInvariant();
            return await db.Services.Where(s => s.ServiceNumber == n).Select(s => (long?)s.Id).FirstOrDefaultAsync(ct);
        }, ct);

    public Task<ServiceDetail> GetDetailAsync(long id, CancellationToken ct = default) => ReadAsync(async db =>
    {
        var s = await db.Services
            .Include(x => x.Customer)
            .Include(x => x.Device)
            .Include(x => x.PreviousService)
            .Include(x => x.Accessories)
            .Include(x => x.Photos)
            .Include(x => x.Shipments)
            .Include(x => x.Quotes).ThenInclude(q => q.Decision)
            .Include(x => x.StatusEvents)
            .Include(x => x.ExternalVisits)
            .Include(x => x.PartNeeds)
            .Include(x => x.Documents)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Servis");

        var deviceServiceCount = await db.Services.CountAsync(x => x.DeviceId == s.DeviceId, ct);

        var latestQuote = s.Quotes.OrderByDescending(q => q.Version).FirstOrDefault();
        var hasValidApproval = latestQuote?.Decision?.Kind == QuoteDecisionKind.Approved;

        // Kasa hareketleri
        var movements = await db.CashMovements.Where(m => m.ServiceId == id).OrderBy(m => m.BusinessDate).ThenBy(m => m.Id).ToListAsync(ct);
        var correctedIds = await db.CashMovements
            .Where(m => m.Type == CashMovementType.Correction && m.RelatedMovementId != null && m.ServiceId == id)
            .Select(m => m.RelatedMovementId!.Value).ToListAsync(ct);
        var correctedSet = correctedIds.ToHashSet();
        long Refundable(CashMovement m)
        {
            var rt = CashLedger.RefundTypeFor(m.Type);
            if (rt is null || correctedSet.Contains(m.Id)) return 0;
            var active = movements.Where(r => r.RelatedMovementId == m.Id && r.Type == rt && !correctedSet.Contains(r.Id)).Sum(r => r.AmountKurus);
            return Math.Max(0, m.AmountKurus - active);
        }
        CashMovementDto Dto(CashMovement m) => new(m.Id, m.Type, m.Flow, m.Sign, m.AmountKurus, m.BusinessDate, m.Method, m.MethodNote,
            m.Category, m.Description, m.RelatedMovementId, m.CorrectionReason, correctedSet.Contains(m.Id), Refundable(m), m.CreatedUtc);

        var payments = movements.Where(m => m.Flow == CashFlow.Income).Select(Dto).ToList();
        var expenses = movements.Where(m => m.Flow == CashFlow.Expense).Select(Dto).ToList();
        var net = payments.Sum(p => p.SignedAmount);

        // Parça kullanımları
        var stockMoves = await db.StockMovements.Include(m => m.StockItem)
            .Where(m => m.ServiceId == id && (m.Type == StockMovementType.ServiceUse || m.Type == StockMovementType.PhysicalReturn))
            .OrderBy(m => m.Id).ToListAsync(ct);
        var usages = stockMoves.Where(m => m.Type == StockMovementType.ServiceUse).Select(m =>
        {
            var returns = stockMoves.Where(r => r.SourceMovementId == m.Id).ToList();
            return new PartUsageDto(m.Id, m.StockItemId, m.StockItem.Sku, m.StockItem.Name, -m.QuantityDelta, -m.ValueDeltaKurus,
                m.BusinessDate, returns.Sum(r => r.QuantityDelta), returns.Sum(r => r.ValueDeltaKurus));
        }).ToList();

        var needItemIds = s.PartNeeds.Where(n => n.StockItemId != null).Select(n => n.StockItemId!.Value).Distinct().ToList();
        var onHand = await db.StockItems.Where(i => needItemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.OnHandQuantity, ct);

        var followUps = await db.Services.Where(x => x.PreviousServiceId == id)
            .OrderBy(x => x.Id)
            .Select(x => new ServiceHistoryItem(x.Id, x.ServiceNumber, x.AcceptedDate, x.Device.Brand + " " + x.Device.Model,
                x.Status, x.Outcome, x.FinalPriceKurus, x.IsWarrantyReturn, x.Customer.Name))
            .ToListAsync(ct);

        return new ServiceDetail
        {
            Id = s.Id,
            ServiceNumber = s.ServiceNumber,
            LegacyNumber = s.LegacyNumber,
            Status = s.Status,
            Outcome = s.Outcome,
            ApprovalRequirement = s.ApprovalRequirement,
            AcceptedUtc = s.AcceptedUtc,
            AcceptedDate = s.AcceptedDate,
            ClosedUtc = s.ClosedUtc,
            ClosedDate = s.ClosedDate,
            IsWarrantyReturn = s.IsWarrantyReturn,
            PreviousServiceId = s.PreviousServiceId,
            PreviousServiceNumber = s.PreviousService?.ServiceNumber,
            CustomerId = s.CustomerId,
            CustomerName = s.Customer.Name,
            CustomerPhone = s.Customer.Phone,
            CustomerEmail = s.Customer.Email,
            CustomerAddress = s.Customer.Address,
            Device = new DeviceSummary(s.Device.Id, s.Device.Type, s.Device.Brand, s.Device.Model, s.Device.SerialNumber, s.Device.Imei, deviceServiceCount),
            Complaint = s.Complaint,
            InspectionNote = s.InspectionNote,
            DamageState = s.DamageState,
            DamageNote = s.DamageNote,
            AccessoryState = s.AccessoryState,
            ArrivalMethod = s.ArrivalMethod,
            TechnicalSummary = s.TechnicalSummary,
            FinalPriceKurus = s.FinalPriceKurus,
            PriceReductionReason = s.PriceReductionReason,
            UnrepairedReason = s.UnrepairedReason,
            DuplicateVisitReason = s.DuplicateVisitReason,
            DeliveryMethod = s.DeliveryMethod,
            DeliveredToName = s.DeliveredToName,
            DeliveredAtUtc = s.DeliveredAtUtc,
            CancelReason = s.CancelReason,
            CancelledUtc = s.CancelledUtc,
            IsHistorical = s.IsHistorical,
            Note = s.Note,
            Accessories = s.Accessories.OrderBy(a => a.Id).Select(a => new AccessoryDto(a.Id, a.Name, a.Quantity, a.ReturnedQuantity, a.Note)).ToList(),
            Photos = s.Photos.OrderBy(p => p.Id).Select(p => new PhotoDto(p.Id, p.FileId, p.RelativePath, p.ThumbnailRelativePath, p.OriginalName, p.ByteLength, p.AddedUtc)).ToList(),
            Shipments = s.Shipments.OrderBy(x => x.Id).Select(x => new ShipmentDto(x.Id, x.Direction, x.Carrier, x.TrackingNumber, x.MissingTrackingReason,
                x.RecipientAddress, x.ShippedDate, x.DeliveryConfirmedDate, x.ReturnReason, x.ReturnedUtc, x.CreatedUtc)).ToList(),
            Quotes = s.Quotes.OrderByDescending(q => q.Version).Select(q => new QuoteDto(q.Id, q.Version, q.Description, q.PriceKurus, q.Note, q.CreatedUtc,
                q.Decision?.Kind, q.Decision?.DecisionDate, q.Decision?.Channel, q.Decision?.Note, q.Id == latestQuote?.Id)).ToList(),
            Events = s.StatusEvents.OrderByDescending(e => e.OccurredUtc).ThenByDescending(e => e.Id)
                .Select(e => new StatusEventDto(e.Id, e.FromStatus, e.ToStatus, e.Outcome, e.Reason, e.Actor, e.OccurredUtc)).ToList(),
            ExternalVisits = s.ExternalVisits.OrderByDescending(x => x.Id).Select(x => new ExternalVisitDto(x.Id, x.Company, x.Purpose, x.SentDate, x.Note, x.ReturnedDate, x.ReturnNote)).ToList(),
            PartNeeds = s.PartNeeds.OrderBy(n => n.Id).Select(n => new PartNeedDto(n.Id, n.StockItemId, n.Description, n.Quantity, n.Note,
                n.StockItemId is { } sid && onHand.TryGetValue(sid, out var oh) ? oh : null)).ToList(),
            PartUsages = usages,
            Payments = payments,
            LinkedExpenses = expenses,
            Documents = s.Documents.OrderByDescending(d => d.CreatedUtc).ThenByDescending(d => d.Id)
                .Select(d => new DocumentDto(d.Id, d.Kind, d.Version, d.Title, d.TemplateVersion, d.Reason, d.CreatedUtc)).ToList(),
            FollowUpServices = followUps,
            Balance = new ServiceBalance(s.FinalPriceKurus, net),
            HasValidApproval = hasValidApproval,
            ApprovedPriceKurus = hasValidApproval ? latestQuote!.PriceKurus : null,
        };
    }, ct);
}
