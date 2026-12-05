#if DEBUG
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;
using TeknikServis.Desktop.ViewModels;
using TeknikServis.Desktop.Views;

namespace TeknikServis.Desktop.Diagnostics;

/// <summary>
/// Yalnızca geliştirme derlemesi: formları kullanıcı gibi doldurup komutları çalıştırarak ana iş akışını arayüz katmanından
/// (ViewModel'ler ve modal iletişim kutuları) uçtan uca sürer; her adımın sonucunu yeniden okunan kayıttan doğrular.
/// Servis katmanı testlerinin göremediği bağlantı hatalarını (alanın modele/servise yanlış aktarımı vb.) yakalamak içindir.
/// </summary>
internal static class UiFlow
{
    public const int TotalSteps = 13;

    public static async Task<int> RunAsync(List<string> log, string outDir)
    {
        var passed = 0;
        void Fail(string step, string detail) => log.Add($"AKIŞ {step}: {detail}");
        bool Expect(bool condition, string step, string detail)
        {
            if (condition) passed++;
            else Fail(step, detail);
            return condition;
        }
        var cash = Options.PaymentMethods.First(m => m.Value == PaymentMethod.Cash);
        var card = Options.PaymentMethods.First(m => m.Value == PaymentMethod.Card);

        // 1) Yeni servis kabulü (yeni müşteri, robot süpürge, aksesuar)
        var ns = new NewServiceViewModel();
        await AppHost.Navigator.NavigateAsync(ns, asRoot: true);
        await Settle();
        var phone = "0533 444 55 " + Random.Shared.Next(10, 99);
        ns.IsPerson = true;
        ns.Name = "Mehmet Demir";
        ns.Phone = phone;
        ns.DeviceType = DeviceType.RobotVacuum;
        ns.Brand = "Roborock";
        ns.Model = "S8 Pro";
        ns.SerialNumber = "00RR" + Random.Shared.Next(100000, 999999);
        ns.Complaint = "Şarj istasyonuna dönmüyor, ana fırçadan ses geliyor.";
        ns.DamageState = PresenceState.None;
        ns.AccessoryState = PresenceState.Present;
        ns.Accessories[0].Name = "Şarj istasyonu";
        ns.Accessories[0].Quantity = "1";
        await Settle(900);
        await Run(ns.SaveCommand);
        var detail = AppHost.Navigator.Current as ServiceDetailViewModel;
        await WaitUntil(() => detail?.D is not null, 10000);
        if (detail?.D is null)
        {
            Fail("1-kabul", $"servis kaydedilmedi veya detay açılmadı. Hata: {ns.ErrorBanner ?? "(yok)"}");
            return passed;
        }
        var d = detail.D;
        Expect(d.Status == ServiceStatus.Accepted && d.CustomerName == "Mehmet Demir" && d.Device.Brand == "Roborock"
               && d.Device.SerialNumber == ns.SerialNumber && d.Accessories.Count == 1 && d.DamageState == PresenceState.None,
            "1-kabul", $"kayıt beklenenden farklı: {d.Status}, {d.CustomerName}, {d.Device.Brand}, S/N {d.Device.SerialNumber}, aksesuar {d.Accessories.Count}");

        async Task<bool> Step(string step, string action, Func<Core.Application.Services.ServiceDetail, bool> check, Func<Core.Application.Services.ServiceDetail, string> describe)
        {
            await Run(detail.Do, action);
            await WaitUntil(() => detail.D is not null && check(detail.D), 5000);
            var cur = detail.D!;
            return Expect(check(cur), step, $"{describe(cur)}. Sayfa hatası: {detail.ErrorBanner ?? "(yok)"}");
        }

        // 2) İnceleme ve onay gerekliliği
        await Run(detail.Do, "inspect");
        await Step("2-inceleme", "approvalRequired",
            x => x.Status == ServiceStatus.Inspecting && x.ApprovalRequirement == ApprovalRequirement.Required,
            x => $"durum {x.Status}, onay {x.ApprovalRequirement}");

        // 3) Teklif (1.300,00 ₺)
        ArmDialog<QuoteDialogViewModel>("3-teklif", log, vm => { vm.Description = "Ana fırça motoru ve şarj kontakları değişimi"; vm.Price = "1.300,00"; });
        await Step("3-teklif", "quote",
            x => x.Status == ServiceStatus.AwaitingApproval && x.CurrentQuote?.PriceKurus == 130000,
            x => $"durum {x.Status}, teklif {x.CurrentQuote?.PriceKurus}");

        // 4) Müşteri onayı
        ArmDialog<QuoteDecisionDialogViewModel>("4-onay", log, vm => { vm.Approved = true; vm.Note = "Telefonla onay verdi."; });
        await Step("4-onay", "decision", x => x.CanRepair && x.ApprovedPriceKurus == 130000,
            x => $"onarım izni {x.CanRepair}, onaylı tutar {x.ApprovedPriceKurus}");

        // 5) Onarıma başla
        await Step("5-onarim", "repair", x => x.Status == ServiceStatus.InRepair, x => $"durum {x.Status}");

        // 6) Kapora 400,00 ₺ nakit
        ArmDialog<PaymentDialogViewModel>("6-kapora", log, vm => { vm.Amount = "400"; vm.Method = cash; });
        await Step("6-kapora", "payment", x => x.Balance.NetCollectedKurus == 40000 && x.Payments.Count == 1,
            x => $"net tahsilat {x.Balance.NetCollectedKurus}, ödeme sayısı {x.Payments.Count}");

        // 7) Teslime hazırla: kesin ücret 1.200,00 ₺ (onaylıdan düşük → gerekçe)
        ArmDialog<CompleteDialogViewModel>("7-teslime-hazir", log, vm =>
        {
            vm.Repaired = true;
            vm.TechnicalSummary = "Ana fırça motoru değiştirildi, şarj kontakları yenilendi; 30 dk test edildi.";
            vm.FinalPrice = "1.200,00";
            vm.PriceReductionReason = "Sadık müşteri indirimi";
        });
        await Step("7-teslime-hazir", "complete",
            x => x.Status == ServiceStatus.ReadyForDelivery && x.FinalPriceKurus == 120000 && x.Outcome == ServiceOutcome.Repaired,
            x => $"durum {x.Status}, kesin ücret {x.FinalPriceKurus}, sonuç {x.Outcome}");

        // 8) Servise bağlı gider 75,50 ₺ (tahsilatı etkilemez)
        ArmDialog<CashEntryDialogViewModel>("8-gider", log, vm => { vm.Amount = "75,50"; vm.Category = "Kargo"; vm.Description = "Parça kargo ücreti"; vm.Method = cash; });
        await Step("8-gider", "expense", x => x.LinkedExpenses.Count == 1 && x.LinkedExpenses[0].AmountKurus == 7550 && x.Balance.NetCollectedKurus == 40000,
            x => $"gider sayısı {x.LinkedExpenses.Count}, tutar {x.LinkedExpenses.FirstOrDefault()?.AmountKurus}, net tahsilat {x.Balance.NetCollectedKurus}");

        // 9) Kalan tahsilat: iletişim kutusu kalan 800,00 ₺'yi önermeli; kartla alınır
        string? suggested = null;
        ArmDialog<PaymentDialogViewModel>("9-tahsilat", log, vm => { suggested = vm.Amount; vm.Method = card; });
        await Step("9-tahsilat", "payment", x => x.Balance.IsSettled && x.Balance.NetCollectedKurus == 120000 && suggested == "800,00",
            x => $"önerilen tutar '{suggested}', net tahsilat {x.Balance.NetCollectedKurus}, kapandı {x.Balance.IsSettled}");

        // 10) Elden teslim (belge sorusuna "Daha sonra")
        ArmDialog<DeliverDialogViewModel>("10-teslim", log, vm => { vm.ReceiverName = "Mehmet Demir"; });
        ArmMessage("10-teslim", log, "Teslim belgesi", "Daha sonra");
        await Step("10-teslim", "deliver",
            x => x.Status == ServiceStatus.Delivered && x.DeliveredToName == "Mehmet Demir" && x.DeliveryMethod == DeliveryMethod.InPerson,
            x => $"durum {x.Status}, teslim alan {x.DeliveredToName}, yöntem {x.DeliveryMethod}");

        // 11) Servis listesinde seri numarasıyla arama
        var list = new ServiceListViewModel();
        await AppHost.Navigator.NavigateAsync(list, asRoot: true);
        await Settle();
        list.Text = d.Device.SerialNumber;
        await Run(list.SearchCommand);
        Expect(list.Results.Items.Count == 1 && list.Results.Items[0].Id == d.Id, "11-arama",
            $"seri no ile arama {list.Results.Items.Count} sonuç döndürdü");

        // 12) Serbest satırlı satış: 350,00 ₺, nakit; onay sorusuna "Satışı tamamla"
        var sale = new SaleEditorViewModel(null);
        await AppHost.Navigator.NavigateAsync(sale, asRoot: true);
        await Settle();
        sale.AddFreeLineCommand.Execute(null);
        sale.Lines[0].Description = "Pervane seti montajı";
        sale.Lines[0].Quantity = "1";
        sale.Lines[0].UnitPrice = "350";
        await Settle(300);
        sale.AddPaymentCommand.Execute(null);
        sale.Payments[0].Method = cash;
        ArmMessage("12-satis", log, "Satışı tamamla", "Satışı tamamla");
        await Run(sale.CompleteCommand);
        await WaitUntil(() => !sale.IsDraft, 5000);
        Expect(!sale.IsDraft && sale.ErrorBanner is null, "12-satis",
            $"satış tamamlanmadı (taslak: {sale.IsDraft}, ödeme satırı tutarı '{sale.Payments.FirstOrDefault()?.Amount}'). Hata: {sale.ErrorBanner ?? "(yok)"}");

        // 13) Şifreli yedek (başarı iletisine "Tamam")
        var backupDir = Path.Combine(outDir, "akis-yedek");
        Directory.CreateDirectory(backupDir);
        var backup = new BackupDialogViewModel { Folder = backupDir, FileName = "akis-yedegi", Password = "Akis-Yedek-Parola-1", Confirm = "Akis-Yedek-Parola-1" };
        ArmDialog<BackupDialogViewModel>("13-yedek", log, _ => { }, waitSeconds: 60);
        ArmMessage("13-yedek", log, "İşlem tamamlandı", "Tamam", waitSeconds: 60);
        var ok = Dialogs.Show(backup);
        var zip = Path.Combine(backupDir, "akis-yedegi.zip");
        Expect(ok && File.Exists(zip) && new FileInfo(zip).Length > 0, "13-yedek", $"yedek oluşmadı (sonuç {ok}). Hata: {backup.ErrorBanner ?? "(yok)"}");

        await AppHost.Navigator.NavigateAsync(new DashboardViewModel(), asRoot: true);
        await Settle();
        return passed;
    }

    /// <summary>Komutu kullanıcı tıklamış gibi çalıştırır ve bitmesini bekler (modal iletişim kutuları bu sırada açılıp kapanır).</summary>
    private static async Task Run(ICommand cmd, object? parameter = null)
    {
        if (!cmd.CanExecute(parameter)) throw new InvalidOperationException("Komut şu anda çalıştırılamıyor.");
        cmd.Execute(parameter);
        if (cmd is AsyncCommand a) await WaitUntil(() => !a.IsRunning, 60000);
        await Settle(250);
    }

    /// <summary>Bir sonraki modal iletişim kutusunu (T) yakalar, doldurur ve "Kaydet"e basar; açılmaz ya da kapanmazsa kaydeder ve iptal eder.</summary>
    private static void ArmDialog<T>(string step, List<string> log, Action<T> fill, int waitSeconds = 15) where T : DialogViewModel
    {
        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            var w = Application.Current.Windows.OfType<DialogWindow>().FirstOrDefault(x => x.IsVisible && x.DataContext is T);
            if (w is null)
            {
                if (DateTime.UtcNow - started > TimeSpan.FromSeconds(15)) { timer.Stop(); log.Add($"AKIŞ {step}: {typeof(T).Name} açılmadı."); }
                return;
            }
            timer.Stop();
            var vm = (T)w.DataContext;
            fill(vm);
            vm.OkCommand.Execute(null);
            var guard = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(waitSeconds) };
            guard.Tick += (_, _) =>
            {
                guard.Stop();
                if (!w.IsVisible) return;
                log.Add($"AKIŞ {step}: {typeof(T).Name} kaydedilemedi: {vm.ErrorBanner ?? "(hata iletisi yok)"}");
                if (vm.CancelCommand.CanExecute(null)) vm.CancelCommand.Execute(null); else w.Close();
            };
            guard.Start();
        };
        timer.Start();
    }

    /// <summary>Başlığı verilen onay/bilgi penceresini yakalar ve belirtilen düğmeye basar.</summary>
    private static void ArmMessage(string step, List<string> log, string title, string button, int waitSeconds = 15)
    {
        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            var w = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.IsVisible && x is not DialogWindow && x.Title == title);
            if (w is null)
            {
                if (DateTime.UtcNow - started > TimeSpan.FromSeconds(waitSeconds)) { timer.Stop(); log.Add($"AKIŞ {step}: \"{title}\" penceresi açılmadı."); }
                return;
            }
            timer.Stop();
            var b = FindChildren<Button>(w).FirstOrDefault(x => x.Content as string == button);
            if (b is null) { log.Add($"AKIŞ {step}: \"{title}\" penceresinde \"{button}\" düğmesi yok."); w.Close(); return; }
            b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        };
        timer.Start();
    }

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < until)
            await Task.Delay(50);
    }

    private static async Task Settle(int ms = 500)
    {
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(ms);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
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
