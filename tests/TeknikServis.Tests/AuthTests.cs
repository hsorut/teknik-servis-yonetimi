using TeknikServis.Core.Application.Auth;
using TeknikServis.Core.Common;
using TeknikServis.Tests.Support;

namespace TeknikServis.Tests;

/// <summary>Tek yerel yönetici, parola, kilitleme ve kurtarma kodu (K25, K26).</summary>
public class AuthTests
{
    private const string Password = "Örnek-Parola-2026!";

    [Fact(DisplayName = "K25 Varsayılan giriş yok; kurulum tek yönetici oluşturur; beş yanlış girişte 30 sn bekleme")]
    public async Task K25()
    {
        await using var h = await TestHost.CreateAsync();
        var auth = h.App.Auth;
        Assert.False(auth.IsConfigured);
        foreach (var guess in new[] { "", "admin", "yonetici", "1234", "password" })
            Assert.Equal(LoginStatus.NotConfigured, auth.Login(guess).Status);

        Assert.Throws<BusinessRuleException>(() => auth.Setup("kisa", "kisa"));
        Assert.Throws<BusinessRuleException>(() => auth.Setup(Password, Password + "x"));
        var code = auth.Setup(Password, Password);
        Assert.False(string.IsNullOrWhiteSpace(code));
        Assert.Throws<BusinessRuleException>(() => auth.Setup(Password, Password)); // ikinci yönetici yok
        Assert.True(auth.IsConfigured);

        // Parola düz metin saklanmaz
        var authFile = await File.ReadAllTextAsync(h.App.Paths.AuthFile);
        Assert.DoesNotContain(Password, authFile);
        Assert.Contains("PBKDF2-SHA256", authFile);
        Assert.Contains("600000", authFile);

        for (int i = 1; i <= 4; i++) Assert.Equal(LoginStatus.WrongCredential, auth.Login("yanlis-parola-" + i).Status);
        var fifth = auth.Login("yanlis-parola-5");
        Assert.Equal(LoginStatus.LockedOut, fifth.Status);
        Assert.Equal(30, fifth.RetryAfterSeconds);
        // Kilit süresince doğru parola da kabul edilmez
        Assert.Equal(LoginStatus.LockedOut, auth.Login(Password).Status);
        h.Clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(LoginStatus.LockedOut, auth.Login(Password).Status);
        h.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(auth.Login(Password).Succeeded);
    }

    [Fact(DisplayName = "K26 Kurtarma koduyla parola sıfırlama; aynı kod tekrar kullanılamaz; veriler korunur")]
    public async Task K26()
    {
        await using var h = await TestHost.CreateAsync();
        var auth = h.App.Auth;
        var code = auth.Setup(Password, Password);
        var s = await h.NewServiceAsync(photos: [h.MakeJpeg("k26.jpg")]);
        var settingsBefore = await h.App.Settings.GetAsync();

        const string newPassword = "Yeni-Güçlü-Parola-42";
        var result = auth.ResetWithRecoveryCode(code.ToLowerInvariant(), newPassword, newPassword);
        Assert.True(result.Result.Succeeded);
        Assert.NotNull(result.NewRecoveryCode);
        Assert.NotEqual(code, result.NewRecoveryCode);

        Assert.True(auth.Login(newPassword).Succeeded);
        Assert.Equal(LoginStatus.WrongCredential, auth.Login(Password).Status);
        var reuse = auth.ResetWithRecoveryCode(code, "Baska-Bir-Parola-99", "Baska-Bir-Parola-99");
        Assert.False(reuse.Result.Succeeded);
        Assert.Null(reuse.NewRecoveryCode);
        Assert.True(auth.ResetWithRecoveryCode(result.NewRecoveryCode!, "Ucuncu-Parola-777", "Ucuncu-Parola-777").Result.Succeeded);

        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Single(d.Photos);
        Assert.True(File.Exists(h.App.Images.ResolvePath(d.Photos[0].RelativePath)));
        Assert.Equal(settingsBefore, await h.App.Settings.GetAsync());

        // Parola değiştirme mevcut parolayı doğrular
        Assert.Equal(LoginStatus.WrongCredential, auth.ChangePassword("yanlis", "Dorduncu-Parola-8", "Dorduncu-Parola-8").Status);
        Assert.True(auth.ChangePassword("Ucuncu-Parola-777", "Dorduncu-Parola-8", "Dorduncu-Parola-8").Succeeded);
    }
}
