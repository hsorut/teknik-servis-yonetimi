using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Media.Imaging;
using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Application.Settings;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;
using TeknikServis.Infrastructure;
using TeknikServis.Infrastructure.Backup;
using TeknikServis.Infrastructure.Files;

namespace TeknikServis.Desktop.ViewModels;

public sealed record ImportHistoryItem(DateTime StartedUtc, string SourceName, string FileName, string? Summary);

public sealed class SettingsViewModel : PageViewModel
{
    private string? _name, _phone, _email, _address, _tax;
    private BitmapSource? _logo;
    private bool _dirty;
    private string _lastBackup = "Henüz yedek alınmadı";
    private IReadOnlyList<ImportHistoryItem> _imports = [];

    public SettingsViewModel()
    {
        SaveCommand = new AsyncCommand(SaveAsync);
        PickLogoCommand = new AsyncCommand(PickLogoAsync);
        RemoveLogoCommand = new AsyncCommand(async () => { if (await RunAsync(() => AppHost.Services.Settings.RemoveLogoAsync())) await LoadAsync(); });
        ChangePasswordCommand = new RelayCommand(() => Dialogs.Show(new ChangePasswordViewModel()));
        LockCommand = new RelayCommand(() => AppHost.Session.Lock());
        BackupCommand = new AsyncCommand(async () => { if (Dialogs.Show(new BackupDialogViewModel())) await LoadAsync(); });
        RestoreCommand = new AsyncCommand(RestoreAsync);
        TemplateCommand = new AsyncCommand(SaveTemplateAsync);
        ImportCommand = new AsyncCommand(() => AppHost.Navigator.NavigateAsync(new ImportViewModel()));
        OpenDataFolderCommand = new RelayCommand(() => OpenFolder(AppHost.Services.Paths.Root));
        OpenLicensesCommand = new RelayCommand(() => OpenFolder(Path.Combine(AppContext.BaseDirectory, "Licenses")));
    }

    public override string Title => "Ayarlar";
    public override NavSection Section => NavSection.Settings;
    public override bool IsDirty => _dirty;

    public string? BusinessName { get => _name; set { if (Set(ref _name, value)) _dirty = true; } }
    public string? Phone { get => _phone; set { if (Set(ref _phone, value)) _dirty = true; } }
    public string? Email { get => _email; set { if (Set(ref _email, value)) _dirty = true; } }
    public string? Address { get => _address; set { if (Set(ref _address, value)) _dirty = true; } }
    public string? TaxInfo { get => _tax; set { if (Set(ref _tax, value)) _dirty = true; } }
    public BitmapSource? Logo { get => _logo; private set => Set(ref _logo, value); }
    public string LastBackup { get => _lastBackup; private set => Set(ref _lastBackup, value); }
    public IReadOnlyList<ImportHistoryItem> Imports { get => _imports; private set => Set(ref _imports, value); }
    public string DataFolder => AppHost.Services.Paths.Root;
    public string Version => "Sürüm " + (Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0");

    public AsyncCommand SaveCommand { get; }
    public AsyncCommand PickLogoCommand { get; }
    public AsyncCommand RemoveLogoCommand { get; }
    public RelayCommand ChangePasswordCommand { get; }
    public RelayCommand LockCommand { get; }
    public AsyncCommand BackupCommand { get; }
    public AsyncCommand RestoreCommand { get; }
    public AsyncCommand TemplateCommand { get; }
    public AsyncCommand ImportCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand OpenLicensesCommand { get; }

    public override async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            var s = await AppHost.Services.Settings.GetAsync();
            _name = s.BusinessName;
            _phone = s.Phone;
            _email = s.Email;
            _address = s.Address;
            _tax = s.TaxInfo;
            RaiseAll();
            _dirty = false;
            Logo = null;
            if (s.LogoRelativePath is { } rel)
            {
                var full = AppHost.Services.Images.ResolvePath(rel);
                if (File.Exists(full)) Logo = ImageStorage.LoadForDisplay(full, 200);
            }
            var last = AppHost.Services.State.LastSuccessfulBackupUtc;
            LastBackup = last is null ? "Henüz yedek alınmadı" : $"Son başarılı yedek: {AppHost.Services.Clock.ToLocal(last.Value):dd.MM.yyyy HH:mm}";
            await using var db = AppHost.Services.DbFactory.CreateContext();
            Imports = await db.ImportSessions.AsNoTracking().OrderByDescending(i => i.Id).Take(20)
                .Select(i => new ImportHistoryItem(i.StartedUtc, i.SourceName, i.FileName, i.Summary)).ToListAsync();
        });
    }

    private async Task SaveAsync()
    {
        if (await RunAsync(() => AppHost.Services.Settings.UpdateAsync(new BusinessInfoInput(BusinessName, Phone, Email, Address, TaxInfo))))
        {
            _dirty = false;
            AppHost.Notifier.Show("İşletme bilgileri kaydedildi. Yeni belgelerde kullanılacak.");
            if (System.Windows.Application.Current.MainWindow?.DataContext is MainViewModel main) main.BusinessName = BusinessName ?? main.BusinessName;
        }
    }

    private async Task PickLogoAsync()
    {
        var f = Dialogs.OpenFile("Logo seç (JPEG/PNG)", Dialogs.ImageFilter);
        if (f is null) return;
        if (await RunAsync(() => AppHost.Services.Settings.SetLogoAsync(f))) await LoadAsync();
    }

    private async Task SaveTemplateAsync()
    {
        var path = Dialogs.SaveFile("Boş içe aktarma şablonunu kaydet", "TeknikServis-IceAktarma-Sablonu.xlsx", Dialogs.ExcelFilter);
        if (path is null) return;
        if (await RunAsync(() => AppHost.Services.ExcelWriter.WriteImportTemplateAsync(path), "Şablon yazılıyor…"))
            AppHost.Notifier.Show("Şablon kaydedildi: " + Path.GetFileName(path));
    }

    private async Task RestoreAsync()
    {
        var vm = new RestoreDialogViewModel();
        if (Dialogs.Show(vm))
        {
            Dialogs.Success("Yedek başarıyla geri yüklendi. Kayıtlar, fotoğraflar ve belgeler yedekteki haline getirildi. Yönetici parolanız değişmedi.");
            if (System.Windows.Application.Current.MainWindow?.DataContext is MainViewModel main) await main.StartAsync();
        }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Klasör açılamadı: " + ex.GetType().Name);
            Dialogs.Error("Klasör açılamadı.");
        }
    }
}

public sealed class BackupDialogViewModel : DialogViewModel
{
    private string? _folder, _fileName, _password, _confirm, _progress;

    public BackupDialogViewModel()
    {
        _fileName = BackupService.DefaultFileName(AppHost.Services.Clock.ToLocal(AppHost.Services.Clock.UtcNow));
        PickFolderCommand = new RelayCommand(() =>
        {
            var f = Dialogs.PickFolder("Yedeğin kaydedileceği klasörü seçin (ör. harici disk)");
            if (f is not null) Folder = f;
        });
    }

    public override string Title => "Yedek al";
    public override string OkText => "Yedeği oluştur";
    public override double DialogWidth => 600;
    public string? Folder { get => _folder; set => Set(ref _folder, value); }
    public string? FileName { get => _fileName; set => Set(ref _fileName, value); }
    public string? Password { get => _password; set => Set(ref _password, value); }
    public string? Confirm { get => _confirm; set => Set(ref _confirm, value); }
    public string? Progress { get => _progress; set => Set(ref _progress, value); }
    public RelayCommand PickFolderCommand { get; }
    public string Info => "Yedek; kayıtları, cihaz fotoğraflarını, belgeleri ve ayarları AES-256 ile şifrelenmiş tek bir dosyada toplar. Yönetici parolanız yedeğe girmez. Yedek parolasını unutmayın: parolasız yedek açılamaz. Yedek sırasında kayıt değişiklikleri kısa süre duraklatılır.";

    protected override async Task SubmitAsync()
    {
        if (string.IsNullOrWhiteSpace(Folder)) throw new BusinessRuleException("Hedef klasörü seçin.", "TargetFolder");
        var err = BackupService.ValidatePassword(Password, Confirm);
        if (err is not null) throw new BusinessRuleException(err, "Password");
        var name = (FileName ?? "").Trim();
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) name += ".zip";
        var overwrite = false;
        if (File.Exists(Path.Combine(Folder, name)))
        {
            if (!Dialogs.Confirm($"\"{name}\" zaten var. Üzerine yazılsın mı? Yeni yedek doğrulanmadan eski dosya değiştirilmez.", "Dosya var", "Üzerine yaz", "Vazgeç"))
                throw new OperationCanceledException();
            overwrite = true;
        }
        var progress = new Progress<string>(m => Progress = m);
        var result = await AppHost.Services.Backup.CreateAsync(Folder, name, Password!, Confirm!, overwrite, progress);
        Password = Confirm = null;
        Dialogs.Success($"Yedek oluşturuldu ve doğrulandı.\n\n{result.FilePath}\n{result.FileCount} dosya · {result.Bytes / 1024.0 / 1024.0:N1} MB\n\nYedeği bilgisayardan ayrı, güvenli bir yerde saklayın.");
    }
}

public sealed class RestoreDialogViewModel : DialogViewModel
{
    private string? _file, _password, _progress, _summary;
    private bool _confirmed;
    private RestoreInspection? _inspection;

    public RestoreDialogViewModel()
    {
        PickFileCommand = new RelayCommand(() =>
        {
            var f = Dialogs.OpenFile("Yedek dosyasını seçin", Dialogs.BackupFilter);
            if (f is not null) { File = f; Reset(); }
        });
        InspectCommand = new AsyncCommand(InspectAsync);
    }

    public override string Title => "Yedekten geri yükle";
    public override string OkText => "Geri yüklemeyi başlat";
    public override bool IsDanger => true;
    public override double DialogWidth => 640;
    public string? File { get => _file; set => Set(ref _file, value); }
    public string? Password { get => _password; set => Set(ref _password, value); }
    public string? Progress { get => _progress; set => Set(ref _progress, value); }
    public string? Summary { get => _summary; private set => Set(ref _summary, value); }
    public bool IsInspected => _inspection is not null;
    public bool Confirmed { get => _confirmed; set => Set(ref _confirmed, value); }
    public RelayCommand PickFileCommand { get; }
    public AsyncCommand InspectCommand { get; }

    private void Reset()
    {
        if (_inspection is not null) AppHost.Services.Backup.Discard(_inspection);
        _inspection = null;
        Summary = null;
        Confirmed = false;
        Raise(nameof(IsInspected));
    }

    private async Task InspectAsync()
    {
        Reset();
        await RunAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(File)) throw new BusinessRuleException("Yedek dosyasını seçin.", "File");
            var progress = new Progress<string>(m => Progress = m);
            _inspection = await AppHost.Services.Backup.InspectAsync(File, Password ?? "", progress);
            var m = _inspection.Manifest;
            var lines = new List<string>
            {
                $"Yedek tarihi: {AppHost.Services.Clock.ToLocal(m.CreatedUtc):dd.MM.yyyy HH:mm} · uygulama sürümü {m.AppVersion}",
                "",
                "Kayıt sayıları (yedek → şu anki veri):",
            };
            foreach (var kv in m.Counts)
                lines.Add($"  {kv.Key}: {kv.Value:N0} → {(_inspection.CurrentCounts.TryGetValue(kv.Key, out var c) ? c : 0):N0}");
            if (_inspection.RequiresSchemaUpgrade) lines.Add("\nYedek eski bir sürüme ait; etkinleştirilirken veri yapısı güncellenecek.");
            Summary = string.Join(Environment.NewLine, lines);
            Raise(nameof(IsInspected));
        }, "Yedek doğrulanıyor…");
        Progress = null;
    }

    protected override async Task SubmitAsync()
    {
        if (_inspection is null) throw new BusinessRuleException("Önce yedeği doğrulayın (\"Yedeği doğrula\").");
        if (!Confirmed) throw new BusinessRuleException("Mevcut verinin yedekle değiştirileceğini onaylayın.", "Confirmed");
        var progress = new Progress<string>(m => Progress = m);
        await AppHost.Services.Backup.ActivateAsync(_inspection, progress);
        _inspection = null;
        Password = null;
    }
}
