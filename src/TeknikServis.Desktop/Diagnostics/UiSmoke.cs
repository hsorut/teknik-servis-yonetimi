#if DEBUG
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Reports;
using TeknikServis.Core.Application.Sales;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;
using TeknikServis.Desktop.Infrastructure;
using TeknikServis.Desktop.ViewModels;
using TeknikServis.Desktop.Views;
using TeknikServis.Infrastructure;

namespace TeknikServis.Desktop.Diagnostics;

/// <summary>
/// Yalnızca geliştirme derlemesi: sentetik veriyle tüm sayfaları ve iletişim kutularını açıp PNG'ye çizer, bağlama hatalarını kaydeder.
/// Teslim (Release) sürümünde derlenmez.
/// </summary>
internal static class UiSmoke
{
    private sealed class BindingErrorListener(List<string> sink) : TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message is not null) lock (sink) sink.Add(message);
        }
    }

    public static async Task RunAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var errors = new List<string>();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrorListener(errors));
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        var log = new List<string>();

        var paths = AppPaths.Default();
        var s = AppServices.Create(paths);
        await s.InitializeAsync();
        AppHost.Initialize(s);
        if (!s.Auth.IsConfigured) s.Auth.Setup("Duman-Testi-Parola-1", "Duman-Testi-Parola-1");
        if (!await s.Settings.IsInitializedAsync())
            await s.Settings.InitializeAsync(new("Örnek Teknik Servis", "0212 000 00 00", "ornek@ornek.test", "Örnek Mah. 1. Sok. No:1 İstanbul", null));

        var ids = await SeedAsync(s);

        // Pencereler (parola kutularının modele aktarımı da denetlenir)
        var passwordBoxesChecked = 0;
        Render(new SetupWindow(), Path.Combine(outDir, "00-ilk-kurulum.png"), log, w => CheckPasswordBoxes(w, "00-ilk-kurulum", log, ref passwordBoxesChecked));
        Render(new LoginWindow(), Path.Combine(outDir, "01-giris.png"), log, w => CheckPasswordBoxes(w, "01-giris", log, ref passwordBoxesChecked));

        var main = new MainWindow { WindowState = WindowState.Normal, Width = 1366, Height = 728, Left = 0, Top = 0 };
        Application.Current.MainWindow = main;
        main.Show();
        await Settle();

        async Task Page(string name, PageViewModel vm)
        {
            try
            {
                await AppHost.Navigator.NavigateAsync(vm, asRoot: true);
                await Settle();
                SaveVisual(main, Path.Combine(outDir, name + ".png"));
                if (vm.ErrorBanner is not null) log.Add($"{name}: HATA BANDI: {vm.ErrorBanner}");
            }
            catch (Exception ex)
            {
                log.Add($"{name}: İSTİSNA {ex.GetType().Name}: {ex.Message}");
            }
        }

        var chartChecks = 0;
        void Check(bool ok, string what)
        {
            if (ok) chartChecks++;
            else log.Add("GRAFİK: " + what);
        }

        var dash = new DashboardViewModel();
        await Page("10-ana-sayfa", dash);
        {
            var chart = FindChildren<CashFlowChart>(main).FirstOrDefault();
            Check(chart?.Trend is { Points.Count: DashboardViewModel.TrendDays, IsEmpty: false }, "ana sayfa kasa grafiği 30 günlük dolu seri göstermiyor");
            Check(chart?.ActualWidth > 300 && chart.ActualHeight > 150, "ana sayfa kasa grafiği çizim alanı çok küçük");
            Check(dash.Trend?.Points[^1].IncomeKurus == dash.Counts?.TodayNetCollectionKurus, "grafiğin bugünkü geliri ana sayfa net tahsilatıyla aynı değil");
            Check(dash.StatusBars.Count == Enum.GetValues<ServiceStatus>().Count(ServiceStatusRules.IsOpen), "durum dağılımı tüm açık durumları sıralamıyor");
            Check(dash.OpenTotal == dash.Counts?.OpenServices, "durum dağılımı toplamı açık servis sayacına eşit değil");
            Check(FindChildren<System.Windows.Controls.Button>(main).Count(b => b.Style == main.TryFindResource("ListRowButton")) == dash.StatusBars.Count,
                "durum dağılımı satırları tıklanabilir düğme olarak çizilmedi");
            if (chart is not null)
            {
                chart.ShowPoint(chart.Trend!.Points.Count - 4);
                await Settle(300);
                SaveVisual(main, Path.Combine(outDir, "10b-ana-sayfa-grafik-ipucu.png"));
                Check(chart.HoverIndex == chart.Trend.Points.Count - 4, "grafik dilim seçimi uygulanmadı");
                chart.ShowPoint(-1);

                // Ana sayfada güne tıklama → Kasa o günle açılır
                var pick = chart.Trend.Points[^2];
                dash.OpenCashRangeCommand.Execute(pick);
                await Settle();
                Check(AppHost.Navigator.Current is CashViewModel opened && opened.From == pick.Start.ToDateTime(TimeOnly.MinValue) && opened.To == pick.End.ToDateTime(TimeOnly.MinValue)
                      && opened.Trend?.Points.Count == 1, "ana sayfa grafiğinden gün seçimi Kasa'yı o günle açmadı");
            }
        }
        await Page("11-servis-listesi", new ServiceListViewModel());
        var intake = new NewServiceViewModel();
        await Page("12-yeni-servis", intake);
        {
            // DJI model listesi: seri başlıklı katalog + kayıtlı diğer modeller + Bilinmiyor + Listede yok
            var picker = intake.ModelPicker;
            var combo = FindChildren<System.Windows.Controls.ComboBox>(main).FirstOrDefault(c => c.Style == main.TryFindResource("ModelPickerCombo") && c.IsVisible);
            var catalogCount = DeviceCatalog.DjiDrones.Sum(g => g.Models.Count);
            Check(combo is not null && !combo.IsEditable, "yeni serviste DJI model alanı açılır liste değil");
            Check(intake.Model is null && picker.Selected is null && combo?.SelectedItem is null && !intake.IsDirty,
                $"boş formda model kendiliğinden seçildi: '{intake.Model}'");
            Check(picker.CatalogCount == catalogCount && picker.Items.Count == catalogCount + 3, $"model listesi beklenen sayıda değil: {picker.Items.Count}");
            Check(picker.View.Groups?.Count == DeviceCatalog.DjiDrones.Count + 2
                  && picker.Items.Any(i => i.Group == DjiModelPicker.SavedGroup && i.Text == "Örnek Model X1"),
                "model listesi seri başlıklarını veya kayıtlı diğer modelleri göstermiyor");
            if (combo is not null)
            {
                picker.Selected = picker.Find("Mini 4 Pro");
                await Settle(200);
                Check(intake.Model == "Mini 4 Pro" && !picker.IsCustom && intake.Brand == "DJI", "listeden model seçimi Model alanına yazılmadı");
                combo.IsDropDownOpen = true;
                await Settle(500);
                if (combo.Template.FindName("PART_Popup", combo) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement popupChild })
                    SaveElement(popupChild, Path.Combine(outDir, "12b-yeni-servis-model-listesi.png"));
                combo.IsDropDownOpen = false;
                SaveVisual(main, Path.Combine(outDir, "12c-yeni-servis-model-secili.png"));

                picker.Selected = DjiModelPicker.Custom;
                await Settle(200);
                var customBox = FindChildren<System.Windows.Controls.TextBox>(main).FirstOrDefault(t => Ui.GetKey(t) == "Model" && t.IsVisible);
                Check(picker.IsCustom && intake.Model is null && customBox is not null, "\"Listede yok\" seçilince model adı kutusu açılmadı");
                SaveVisual(main, Path.Combine(outDir, "12d-yeni-servis-listede-yok.png"));

                intake.DeviceType = DeviceType.RobotVacuum;
                await Settle(200);
                Check(intake.Model is null && intake.Brand is null && !combo.IsVisible
                      && FindChildren<System.Windows.Controls.TextBox>(main).Any(t => Ui.GetKey(t) == "Model" && t.IsVisible),
                    "robot süpürgede model serbest metin değil veya DJI bilgisi temizlenmedi");
                intake.DeviceType = DeviceType.DjiDrone;
                await Settle(200);
                Check(intake.Brand == "DJI" && picker.Selected is null && combo.IsVisible, "DJI drone'a dönünce marka DJI ve boş model listesi gelmedi");
            }
        }
        await Page("13-servis-detay-onarimda", new ServiceDetailViewModel(ids.InRepair));
        await Page("14-servis-detay-teslim", new ServiceDetailViewModel(ids.Delivered));
        await Page("15-servis-detay-onay", new ServiceDetailViewModel(ids.Awaiting));
        await Page("16-musteriler", new CustomerListViewModel());
        await Page("17-musteri-detay", new CustomerDetailViewModel(ids.Customer));
        await Page("18-stok", new StockListViewModel());
        await Page("19-stok-detay", new StockDetailViewModel(ids.Item));
        await Page("20-satislar", new SaleListViewModel());
        await Page("21-satis-yeni", new SaleEditorViewModel(null));
        await Page("22-satis-tamamlanan", new SaleEditorViewModel(ids.Sale));
        var cash = new CashViewModel();
        await Page("23-kasa", cash);
        {
            var today = s.Clock.Today;
            var first = new DateOnly(today.Year, today.Month, 1);
            var chart = FindChildren<CashFlowChart>(main).FirstOrDefault();
            Check(chart?.Trend is { Bucket: TrendBucket.Day } tr && tr.Points.Count == today.DayNumber - first.DayNumber + 1, "kasa grafiği bu ayın günlerini göstermiyor");
            Check(cash.Trend?.IncomeKurus == cash.Report?.NetIncomeKurus && cash.Trend?.ExpenseKurus == cash.Report?.NetExpenseKurus, "kasa grafiği toplamı özet kartlarıyla aynı değil");
            Check(cash.MethodBars.Count > 0 && cash.MethodBars[0].Ratio == 1, "ödeme yöntemi payı listesi boş veya sıralı değil");
            var picker = FindChildren<System.Windows.Controls.Primitives.DatePickerTextBox>(main).FirstOrDefault();
            Check(picker is not null && System.Text.RegularExpressions.Regex.IsMatch(picker.Text, @"^\d{2}\.\d{2}\.\d{4}$"), $"tarih seçici gg.aa.yyyy göstermiyor: '{picker?.Text}'");
        }
        for (int t = 1; t <= 5; t++)
        {
            cash.SelectedTab = t;
            await Settle();
            SaveVisual(main, Path.Combine(outDir, $"23-kasa-sekme{t}.png"));
        }
        {
            // Grafikten gün seçimi → yalnızca o gün; "Önceki aralığa dön" ilk aralığı geri getirir
            var before = (cash.From, cash.To);
            var day = cash.Trend!.Points[^1];
            var expectChange = cash.Trend.Points.Count > 1; // ayın ilk günü aralık zaten tek gündür
            cash.DrillCommand.Execute(day);
            await Settle();
            Check(cash.From == day.Start.ToDateTime(TimeOnly.MinValue) && cash.To == day.End.ToDateTime(TimeOnly.MinValue) && cash.CanRestoreRange == expectChange && cash.SelectedTab == 0,
                "grafikten gün seçimi tarih süzgecini uygulamadı");
            Check(cash.Movements.Total == cash.Report?.MovementCount, "gün seçiminden sonra hareket listesi ile özet aynı süzgeçte değil");
            SaveVisual(main, Path.Combine(outDir, "23b-kasa-gun-secimi.png"));
            cash.RestoreRangeCommand.Execute(null);
            await Settle();
            Check((cash.From, cash.To) == before && !cash.CanRestoreRange, "önceki aralığa dönülemedi");

            var topMethod = (PaymentMethod)cash.MethodBars[0].Parameter!;
            cash.MethodFilterCommand.Execute(topMethod);
            await Settle();
            Check(cash.Method.Value == topMethod && cash.MethodBars.Count == 1, "ödeme yöntemine tıklama listeyi süzmedi");
            cash.MethodFilterCommand.Execute(topMethod);
            await Settle();
            Check(cash.Method.Value is null, "ödeme yöntemine ikinci tıklama süzgeci kaldırmadı");

            cash.PresetCommand.Execute("year");
            await Settle();
            var yearDays = s.Clock.Today.DayOfYear;
            var (bucket, count) = yearDays > ReportService.MaxDailyBuckets ? (TrendBucket.Month, s.Clock.Today.Month) : (TrendBucket.Day, yearDays);
            Check(cash.Trend?.Bucket == bucket && cash.Trend.Points.Count == count, "yıllık aralık beklenen dilimlere ayrılmadı");
            SaveVisual(main, Path.Combine(outDir, "23c-kasa-yillik.png"));
        }
        await Page("24-ayarlar", new SettingsViewModel());
        await Page("25-ice-aktarma", new ImportViewModel());

        // Servis detayı sekmeleri
        await AppHost.Navigator.NavigateAsync(new ServiceDetailViewModel(ids.InRepair), asRoot: true);
        await Settle();
        var tabs = FindChildren<System.Windows.Controls.TabControl>(main).FirstOrDefault();
        if (tabs is not null)
        {
            for (int t = 0; t < tabs.Items.Count; t++)
            {
                tabs.SelectedIndex = t;
                await Settle();
                SaveVisual(main, Path.Combine(outDir, $"30-detay-sekme{t}.png"));
            }
        }

        // İletişim kutuları
        var detail = await s.ServiceQueries.GetDetailAsync(ids.InRepair);
        var delivered = await s.ServiceQueries.GetDetailAsync(ids.Delivered);
        var awaiting = await s.ServiceQueries.GetDetailAsync(ids.Awaiting);
        var stockItem = await s.Stock.GetAsync(ids.Item);
        var sale = await s.Sales.GetAsync(ids.Sale);
        var dialogs = new (string, DialogViewModel)[]
        {
            ("40-gerekce", new ReasonDialogViewModel("İptal", "Gerekçe", "Tamam", true, _ => Task.CompletedTask, "Açıklama metni")),
            ("41-teklif", new QuoteDialogViewModel(ids.Awaiting, 2)),
            ("42-karar", new QuoteDecisionDialogViewModel(awaiting.CurrentQuote!)),
            ("43-dis-servis", new ExternalSendDialogViewModel(ids.InRepair, true)),
            ("44-dis-donus", new ExternalReturnDialogViewModel(ids.InRepair, true)),
            ("45-tamamla", new CompleteDialogViewModel(detail)),
            ("46-teslim", new DeliverDialogViewModel(detail)),
            ("47-kargo", new ShipDialogViewModel(detail)),
            ("48-tarih", new DateDialogViewModel("Teyit", "Tarih", "Kaydet", _ => Task.CompletedTask)),
            ("49-tahsilat", new PaymentDialogViewModel(detail)),
            ("50-iade", new RefundDialogViewModel(1, 10000, PaymentMethod.Cash, s.Clock.Today, false)),
            ("51-duzeltme", new CorrectionDialogViewModel(1, "Servis tahsilatı · 100,00 ₺")),
            ("52-parca-kullan", new ConsumePartDialogViewModel(ids.InRepair)),
            ("53-parca-ihtiyac", new PartNeedDialogViewModel(ids.InRepair)),
            ("54-kabul-duzelt", new IntakeCorrectionDialogViewModel(detail)),
            ("55-cihaz-duzelt", new DeviceEditDialogViewModel(detail.Device, await s.Devices.SavedModelsAsync(DeviceType.DjiDrone))),
            ("56-gelir-gider", new CashEntryDialogViewModel(null)),
            ("57-musteri", new CustomerEditDialogViewModel(null)),
            ("58-stok-karti", new StockItemDialogViewModel(stockItem)),
            ("59-satin-alma", new PurchaseDialogViewModel(stockItem) { HasPayment = true }),
            ("60-sayim", new CountDialogViewModel(stockItem)),
            ("61-urun-sec", new StockPickDialogViewModel()),
            ("62-satis-iade", new SaleReturnDialogViewModel(sale)),
            ("63-kurtarma", new RecoveryResetViewModel()),
            ("64-parola", new ChangePasswordViewModel()),
            ("65-yedek", new BackupDialogViewModel()),
            ("66-geri-yukle", new RestoreDialogViewModel()),
            ("67-tutar", new CashAmountDialogViewModel("Düzeltme ödemesi", "Açıklama", 5000, (_, _, _, _) => Task.CompletedTask)),
        };
        foreach (var (name, vm) in dialogs)
        {
            try
            {
                var w = new DialogWindow(vm) { Owner = main, WindowStartupLocation = WindowStartupLocation.Manual, Left = 10, Top = 10 };
                w.Show();
                await Settle(800);
                SaveVisual(w, Path.Combine(outDir, name + ".png"));
                CheckPasswordBoxes(w, name, log, ref passwordBoxesChecked,
                    expectBoxes: vm is RecoveryResetViewModel or ChangePasswordViewModel or BackupDialogViewModel or RestoreDialogViewModel);
                w.Close();
            }
            catch (Exception ex)
            {
                log.Add($"{name}: İSTİSNA {ex.GetType().Name}: {ex.Message}");
            }
        }

        // Belge önizleme
        try
        {
            var doc = await s.Documents.GetOrCreateAsync(ids.Delivered, DocumentKind.AcceptanceReceipt);
            DocumentPreviewWindow.Show(doc);
            await Settle(2500);
            var pw = Application.Current.Windows.OfType<DocumentPreviewWindow>().FirstOrDefault();
            if (pw is not null)
            {
                SaveVisual(pw, Path.Combine(outDir, "70-belge-onizleme.png"));
                pw.Close();
            }
        }
        catch (Exception ex)
        {
            log.Add($"Belge önizleme: İSTİSNA {ex.GetType().Name}: {ex.Message}");
        }

        // Referans ekran: 1366×768 piksel, %125 ölçek ≈ 1093×580 DIP kullanılabilir alan (PRD §2)
        main.Width = 1093;
        main.Height = 580;
        await Settle();
        await Page("90-dar-ana-sayfa", new DashboardViewModel());
        await Page("91-dar-servis-listesi", new ServiceListViewModel());
        var narrowIntake = new NewServiceViewModel();
        await Page("92-dar-yeni-servis", narrowIntake);
        Check(narrowIntake.Model is null && !narrowIntake.IsDirty, $"dar ekranda boş formda model kendiliğinden seçildi: '{narrowIntake.Model}'");
        await Page("93-dar-servis-detay", new ServiceDetailViewModel(ids.InRepair));
        await Page("94-dar-satis-yeni", new SaleEditorViewModel(null));
        await Page("95-dar-kasa", new CashViewModel());
        await Page("96-dar-ayarlar", new SettingsViewModel());
        await Page("97-dar-stok-detay", new StockDetailViewModel(ids.Item));
        {
            var w = new DialogWindow(new CompleteDialogViewModel(detail)) { Owner = main, WindowStartupLocation = WindowStartupLocation.Manual, Left = 10, Top = 10, MaxHeight = 560 };
            w.Show();
            await Settle(800);
            SaveVisual(w, Path.Combine(outDir, "98-dar-tamamla.png"));
            w.Close();
        }

        // Arayüz akış senaryosu (kabul → teklif → onay → onarım → tahsilat → teslim, satış, yedek)
        var flowPassed = 0;
        try { flowPassed = await UiFlow.RunAsync(log, outDir); }
        catch (Exception ex) { log.Add($"AKIŞ: İSTİSNA {ex.GetType().Name}: {ex.Message}"); }
        if (flowPassed != UiFlow.TotalSteps) log.Add($"AKIŞ: {flowPassed}/{UiFlow.TotalSteps} adım doğrulandı.");

        // Kilit ekranı
        AppHost.Session.Lock();
        await Settle();
        SaveVisual(main, Path.Combine(outDir, "80-kilit.png"));
        CheckPasswordBoxes(main, "80-kilit", log, ref passwordBoxesChecked);
        AppHost.Session.Unlock();

        lock (errors) log.AddRange(errors.Distinct().Select(e => "BAĞLAMA: " + e));
        if (passwordBoxesChecked < 12) log.Add($"Parola denetimi: beklenen en az 12 kutu, denetlenen {passwordBoxesChecked}.");
        if (chartChecks != ChartCheckCount) log.Add($"GRAFİK: {chartChecks}/{ChartCheckCount} denetim geçti.");
        await File.WriteAllLinesAsync(Path.Combine(outDir, "rapor.txt"),
            log.Count == 0
                ? ["Sorun bulunmadı.", $"Parola kutusu → model aktarımı denetlenen kutu: {passwordBoxesChecked}", $"Arayüz akış senaryosu: {flowPassed}/{UiFlow.TotalSteps} adım doğrulandı.",
                   $"Grafik, model listesi ve tarih biçimi denetimi: {chartChecks}/{ChartCheckCount} geçti."]
                : log);
        Application.Current.Shutdown(0);
    }

    private const int ChartCheckCount = 27;

    private sealed record SeedIds(long Customer, long InRepair, long Delivered, long Awaiting, long Item, long Sale);

    private static async Task<SeedIds> SeedAsync(AppServices s)
    {
        var existing = await s.ServiceQueries.SearchAsync(new ServiceFilter(), 1);
        var item = await s.Stock.CreateItemAsync(new StockItemInput("GMB-" + Guid.NewGuid().ToString("N")[..4], "Gimbal motoru (Mini 3)", StockCategory.Part, "DJI", "Mini 3", 45000, 2));
        await s.Stock.PurchaseAsync(new PurchaseInput(item, 6, 25000, s.Clock.Today, "Örnek Tedarikçi", null, new PurchasePaymentInput(150000, PaymentMethod.Transfer, null, s.Clock.Today)), Guid.NewGuid().ToString("N"));

        var cust = await s.Customers.CreateAsync(new CustomerInput(CustomerKind.Person, "Ayşe Yılmaz", "0532 111 22 " + Random.Shared.Next(10, 99), "ayse@ornek.test", "Örnek Mah. 2. Sok. No:3 Kadıköy/İstanbul", null));
        NewServiceInput Input(string complaint, string model = "Mini 3 Pro") => new()
        {
            CustomerId = cust, DeviceType = DeviceType.DjiDrone, Brand = "DJI", Model = model, Complaint = complaint,
            DamageState = PresenceState.Present, DamageNote = "Sol ön kolda çizik", AccessoryState = PresenceState.Present,
            Accessories = [new("Kumanda (RC-N1)", 1, null), new("Akıllı batarya", 2, "Biri şişkin")],
        };
        var r1 = await s.Intake.CreateAsync(Input("Gimbal titriyor, görüntü kayboluyor."));
        await s.Workflow.StartInspectionAsync(r1.ServiceId);
        await s.Workflow.SetApprovalRequirementAsync(r1.ServiceId, ApprovalRequirement.NotRequired);
        await s.Workflow.StartRepairAsync(r1.ServiceId);
        await s.Workflow.ConsumePartAsync(r1.ServiceId, item, 1, s.Clock.Today, Guid.NewGuid().ToString("N"));
        await s.Workflow.AddPartNeedAsync(r1.ServiceId, null, "Şerit kablo", 1, null);
        await s.Cash.AddServicePaymentAsync(r1.ServiceId, new(30000, PaymentMethod.Cash, null, s.Clock.Today, null), Guid.NewGuid().ToString("N"));

        var r2 = await s.Intake.CreateAsync(Input("Pervane kırık."));
        await s.Workflow.StartInspectionAsync(r2.ServiceId);
        await s.Workflow.SetApprovalRequirementAsync(r2.ServiceId, ApprovalRequirement.NotRequired);
        await s.Workflow.StartRepairAsync(r2.ServiceId);
        await s.Workflow.CompleteAsync(r2.ServiceId, new(ServiceOutcome.Repaired, "Pervane seti değiştirildi, uçuş testi yapıldı.", 75000, null, null));
        await s.Cash.AddServicePaymentAsync(r2.ServiceId, new(75000, PaymentMethod.Card, null, s.Clock.Today, null), Guid.NewGuid().ToString("N"));
        await s.Workflow.DeliverInPersonAsync(r2.ServiceId, new("Ayşe Yılmaz", s.Clock.Today, new TimeOnly(0, 1), []));

        var r3 = await s.Intake.CreateAsync(Input("Kamera açılmıyor."));
        await s.Workflow.StartInspectionAsync(r3.ServiceId);
        await s.Workflow.CreateQuoteAsync(r3.ServiceId, "Kamera modülü değişimi", 220000, null);

        // Katalogda olmayan (sentetik) bir model: "Kayıtlı diğer modeller" grubunda görünmeli
        await s.Intake.CreateAsync(Input("Açılmıyor.", "Örnek Model X1"));

        var saleId = await s.Sales.SaveDraftAsync(null, new SaleDraftInput(s.Clock.Today, cust, null, null,
            [new SaleLineInput(item, null, 1, 45000, 0), new SaleLineInput(null, "Kalibrasyon hizmeti", 1, 25000, 5000)]));
        await s.Sales.CompleteAsync(saleId, [new SalePaymentInput(65000, PaymentMethod.Cash, null)]);
        // Grafikler için son 30 güne yayılmış sentetik gelir/gider (sabit tohumlu, her çalıştırmada aynı)
        var rnd = new Random(20261205);
        var methods = new[] { PaymentMethod.Cash, PaymentMethod.Card, PaymentMethod.Transfer };
        for (var d = 29; d >= 1; d--)
        {
            var date = s.Clock.Today.AddDays(-d);
            if (date.DayOfWeek == DayOfWeek.Sunday) continue;
            await s.Cash.AddOtherIncomeAsync(new IncomeInput(rnd.Next(4, 36) * 10000L, methods[rnd.Next(methods.Length)], null, date, "Diğer gelir", "Örnek gelir"), Guid.NewGuid().ToString("N"));
            if (d % 4 == 0)
                await s.Cash.AddExpenseAsync(new ExpenseInput(rnd.Next(3, 15) * 10000L, methods[rnd.Next(2)], null, date, d % 8 == 0 ? "Kira" : "Kargo", "Örnek gider"), Guid.NewGuid().ToString("N"));
        }
        _ = existing;
        return new SeedIds(cust, r1.ServiceId, r2.ServiceId, r3.ServiceId, item, saleId);
    }

    private static async Task Settle(int ms = 600)
    {
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(ms);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void Render(Window w, string path, List<string> log, Action<Window>? check = null)
    {
        try
        {
            w.Show();
            w.UpdateLayout();
            Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            SaveVisual(w, path);
            check?.Invoke(w);
            w.Hide();
        }
        catch (Exception ex)
        {
            log.Add($"{Path.GetFileName(path)}: İSTİSNA {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Görünen her bağlı parola kutusuna kullanıcı yazmış gibi değer verir ve modelin aldığını, temizlemenin de modele
    /// yansıdığını doğrular. (Model başlangıçta "" iken aktarımın kopması gibi hataları yakalar.)
    /// </summary>
    private static void CheckPasswordBoxes(Window w, string name, List<string> log, ref int count, bool expectBoxes = true)
    {
        var boxes = FindChildren<System.Windows.Controls.PasswordBox>(w)
            .Where(b => b.IsVisible && System.Windows.Data.BindingOperations.IsDataBound(b, PasswordAssist.PasswordProperty))
            .ToList();
        if (boxes.Count == 0 && expectBoxes) log.Add($"{name}: denetlenecek parola kutusu bulunamadı.");
        for (int i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            var expr = System.Windows.Data.BindingOperations.GetBindingExpression(box, PasswordAssist.PasswordProperty);
            string? Model() => expr?.ResolvedSource is { } src && expr.ResolvedSourcePropertyName is { } prop
                ? src.GetType().GetProperty(prop)?.GetValue(src) as string
                : "<çözülemedi>";
            var sample = "Duman-Parola-" + (i + 1);
            box.Password = sample;
            var got = Model();
            if (got != sample) log.Add($"{name}: parola kutusu {i + 1} modele aktarılmadı (model: '{got ?? "null"}').");
            box.Password = "";
            if (!string.IsNullOrEmpty(Model())) log.Add($"{name}: parola kutusu {i + 1} temizlendiğinde model temizlenmedi.");
            count++;
        }
    }

    private static void SaveVisual(Window w, string path)
    {
        if (w.Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(w);
        var width = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0) return;
        var rtb = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void SaveElement(FrameworkElement root, string path)
    {
        var dpi = VisualTreeHelper.GetDpi(root);
        var width = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0) return;
        var rtb = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in FindChildren<T>(c)) yield return x;
        }
    }
}
#endif
