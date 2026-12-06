using TeknikServis.Core.Application.Auth;
using TeknikServis.Core.Application.Settings;
using TeknikServis.Core.Common;
using TeknikServis.Desktop.Infrastructure;
using TeknikServis.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

/// <summary>İlk kurulum: işletme adı, yerel parola ve teyit, isteğe bağlı iletişim ve logo (PRD §13.2).</summary>
public sealed class SetupViewModel : ViewModelBase
{
    private string _businessName = "";
    private string? _phone, _email, _address, _logoPath;
    private string _password = "", _confirm = "";

    public SetupViewModel()
    {
        SubmitCommand = new AsyncCommand(SubmitAsync, () => !IsBusy);
        PickLogoCommand = new RelayCommand(() =>
        {
            var f = Dialogs.OpenFile("Logo seç (isteğe bağlı)", Dialogs.ImageFilter);
            if (f is not null) LogoPath = f;
        });
        ClearLogoCommand = new RelayCommand(() => LogoPath = null);
    }

    public string BusinessName { get => _businessName; set => Set(ref _businessName, value); }
    public string? Phone { get => _phone; set => Set(ref _phone, value); }
    public string? Email { get => _email; set => Set(ref _email, value); }
    public string? Address { get => _address; set => Set(ref _address, value); }
    public string? LogoPath { get => _logoPath; set => Set(ref _logoPath, value); }
    public string Password { get => _password; set => Set(ref _password, value); }
    public string Confirm { get => _confirm; set => Set(ref _confirm, value); }

    public AsyncCommand SubmitCommand { get; }
    public RelayCommand PickLogoCommand { get; }
    public RelayCommand ClearLogoCommand { get; }

    public string? RecoveryCode { get; private set; }
    public event Action? Completed;

    private async Task SubmitAsync()
    {
        var ok = await RunAsync(async () =>
        {
            var v = new Validator();
            var name = v.Required(BusinessName, "BusinessName", "İşletme unvanı", Limits.BusinessName);
            v.Optional(Phone, "Phone", "Telefon", 40);
            v.Optional(Email, "Email", "E-posta", Limits.Email);
            v.Optional(Address, "Address", "Adres", 500);
            var pwError = AuthService.ValidateNewPassword(Password, Confirm);
            if (pwError is not null) v.Add(Password.Length >= AuthService.MinPasswordLength && Password.Length <= AuthService.MaxPasswordLength ? "Confirm" : "Password", pwError);
            v.ThrowIfAny();

            var s = AppHost.Services;
            var input = new BusinessInfoInput(name, Phone, Email, Address, null);
            RecoveryCode = await Task.Run(() => s.Auth.Setup(Password, Confirm));
            await s.Settings.InitializeAsync(input);
            if (LogoPath is not null)
            {
                try { await s.Settings.SetLogoAsync(LogoPath); }
                catch (BusinessRuleException ex) { Dialogs.Warning("Logo eklenemedi: " + ex.Message + "\nLogoyu daha sonra Ayarlar'dan ekleyebilirsiniz."); }
            }
            await s.Settings.RecordAdminEventAsync("Yönetici hesabı oluşturuldu", "İlk kurulum tamamlandı");
            AppLog.Info("İlk kurulum tamamlandı.");
        }, "Hesap oluşturuluyor…");
        if (ok)
        {
            Password = "";
            Confirm = "";
            Completed?.Invoke();
        }
    }
}

/// <summary>Giriş ve kilit ekranı modeli.</summary>
public sealed class LoginViewModel : ViewModelBase
{
    private string _password = "";

    public LoginViewModel()
    {
        LoginCommand = new AsyncCommand(LoginAsync, () => !IsBusy);
        ForgotCommand = new RelayCommand(Forgot);
    }

    public string Password { get => _password; set => Set(ref _password, value); }
    public AsyncCommand LoginCommand { get; }
    public RelayCommand ForgotCommand { get; }
    public string BusinessName { get; set; } = "Teknik Servis";

    public event Action? Succeeded;

    private async Task LoginAsync()
    {
        ClearErrors();
        if (string.IsNullOrEmpty(Password))
        {
            Errors.Set("Password", "Parolayı girin.");
            RequestFocus("Password");
            return;
        }
        IsBusy = true;
        BusyText = "Doğrulanıyor…";
        LoginResult result;
        try
        {
            var pw = Password;
            result = await Task.Run(() => AppHost.Services.Auth.Login(pw));
        }
        finally
        {
            IsBusy = false;
            BusyText = null;
        }
        switch (result.Status)
        {
            case LoginStatus.Success:
                Password = "";
                Succeeded?.Invoke();
                break;
            case LoginStatus.LockedOut:
                Password = "";
                Errors.Set("Password", $"Çok sayıda yanlış deneme. {result.RetryAfterSeconds} saniye sonra tekrar deneyin.");
                break;
            case LoginStatus.NotConfigured:
                Errors.Set("Password", "Yönetici hesabı bulunamadı.");
                break;
            default:
                Password = "";
                Errors.Set("Password", "Parola yanlış.");
                RequestFocus("Password");
                break;
        }
    }

    private void Forgot()
    {
        var vm = new RecoveryResetViewModel();
        if (Dialogs.Show(vm) && vm.NewRecoveryCode is not null)
        {
            Views.RecoveryCodeWindow.ShowCode(vm.NewRecoveryCode, "Parolanız yenilendi. Eski kurtarma kodu artık geçersiz; yeni kurtarma kodunuzu güvenli bir yere kaydedin.");
            Succeeded?.Invoke();
        }
    }
}

public sealed class RecoveryResetViewModel : DialogViewModel
{
    private string _code = "", _password = "", _confirm = "";

    public override string Title => "Kurtarma koduyla parola yenile";
    public override string OkText => "Parolayı yenile";

    public string Code { get => _code; set => Set(ref _code, value); }
    public string Password { get => _password; set => Set(ref _password, value); }
    public string Confirm { get => _confirm; set => Set(ref _confirm, value); }
    public string? NewRecoveryCode { get; private set; }

    protected override async Task SubmitAsync()
    {
        if (string.IsNullOrWhiteSpace(Code)) throw new BusinessRuleException("Kurtarma kodunu girin.", "Code");
        var err = AuthService.ValidateNewPassword(Password, Confirm);
        if (err is not null) throw new BusinessRuleException(err, "Password");
        var (code, pw, confirm) = (Code, Password, Confirm);
        var result = await Task.Run(() => AppHost.Services.Auth.ResetWithRecoveryCode(code, pw, confirm));
        if (result.Result.Status == LoginStatus.LockedOut)
            throw new BusinessRuleException($"Çok sayıda yanlış deneme. {result.Result.RetryAfterSeconds} saniye sonra tekrar deneyin.", "Code");
        if (!result.Result.Succeeded) throw new BusinessRuleException("Kurtarma kodu geçersiz veya daha önce kullanılmış.", "Code");
        NewRecoveryCode = result.NewRecoveryCode;
        await AppHost.Services.Settings.RecordAdminEventAsync("Parola kurtarma koduyla yenilendi", null);
        Password = Confirm = "";
    }
}

public sealed class ChangePasswordViewModel : DialogViewModel
{
    private string _current = "", _password = "", _confirm = "";

    public override string Title => "Parola değiştir";
    public override string OkText => "Parolayı değiştir";

    public string Current { get => _current; set => Set(ref _current, value); }
    public string Password { get => _password; set => Set(ref _password, value); }
    public string Confirm { get => _confirm; set => Set(ref _confirm, value); }

    protected override async Task SubmitAsync()
    {
        var err = AuthService.ValidateNewPassword(Password, Confirm);
        if (err is not null) throw new BusinessRuleException(err, "Password");
        var (cur, pw, confirm) = (Current, Password, Confirm);
        var result = await Task.Run(() => AppHost.Services.Auth.ChangePassword(cur, pw, confirm));
        if (result.Status == LoginStatus.LockedOut)
            throw new BusinessRuleException($"Çok sayıda yanlış deneme. {result.RetryAfterSeconds} saniye sonra tekrar deneyin.", "Current");
        if (!result.Succeeded) throw new BusinessRuleException("Mevcut parola yanlış.", "Current");
        await AppHost.Services.Settings.RecordAdminEventAsync("Parola değiştirildi", null);
        Current = Password = Confirm = "";
        AppHost.Notifier.Show("Parola değiştirildi.");
    }
}
