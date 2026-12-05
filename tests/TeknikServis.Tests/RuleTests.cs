using TeknikServis.Core.Application.Auth;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Tests;

/// <summary>Para, telefon, IMEI, stok matematiği ve durum geçiş tablosu birim testleri.</summary>
public class RuleTests
{
    [Theory]
    [InlineData("1.250,50", 125050)]
    [InlineData("1250,5", 125050)]
    [InlineData("1250", 125000)]
    [InlineData("0,01", 1)]
    [InlineData("999.999.999,99", 99999999999)]
    [InlineData("1.250 ₺", 125000)]
    [InlineData(" 300 TL ", 30000)]
    public void Money_parses_tr_input(string input, long expected)
    {
        Assert.True(Money.TryParse(input, out var k, out var err), err);
        Assert.Equal(expected, k);
    }

    [Theory]
    [InlineData("-5")]
    [InlineData("1,234")]
    [InlineData("1.25,50")]
    [InlineData("1,250.50")]
    [InlineData("12a")]
    [InlineData("1.000.000.000,00")]
    [InlineData("")]
    [InlineData("1,")]
    public void Money_rejects_invalid_input(string input)
    {
        Assert.False(Money.TryParse(input, out _, out var err));
        Assert.False(string.IsNullOrEmpty(err));
    }

    [Fact]
    public void Money_formats_tr()
    {
        Assert.Equal("1.250,50 ₺", Money.Format(125050));
        Assert.Equal("0,00 ₺", Money.Format(0));
        Assert.Equal("-100,00 ₺", Money.Format(-10000));
    }

    [Theory]
    [InlineData("0532 111 22 33", "5321112233")]
    [InlineData("+90 (532) 111-22-33", "5321112233")]
    [InlineData("905321112233", "5321112233")]
    [InlineData("5321112233", "5321112233")]
    [InlineData("+49 30 1234567", "49301234567")]
    public void Phone_key_normalization(string input, string key)
    {
        Assert.True(Normalizers.TryNormalizePhone(input, out var display, out var k, out _));
        Assert.Equal(key, k);
        Assert.Equal(input.Trim(), display);
    }

    [Theory]
    [InlineData("123456")]
    [InlineData("1234567890123456")]
    [InlineData("0532 abc")]
    public void Phone_rejects_invalid(string input) => Assert.False(Normalizers.TryNormalizePhone(input, out _, out _, out _));

    [Fact]
    public void Imei_and_serial_rules()
    {
        Assert.True(Normalizers.TryNormalizeImei("35 693803 564380 9", out var imei, out _));
        Assert.Equal("356938035643809", imei);
        Assert.False(Normalizers.TryNormalizeImei("35693803564380", out _, out _));
        Assert.True(Normalizers.TryNormalizeImei("", out var none, out _));
        Assert.Null(none);
        Assert.Equal("0001ABC-23", Normalizers.SerialKey(" 0001abc-23 "));
        Assert.Equal("ismail sahin", Normalizers.SearchKey("İSMAİL ŞAHİN"));
        Assert.Equal(Normalizers.SearchKey("ISMAIL SAHIN"), Normalizers.SearchKey("İsmail Şahin"));
    }

    [Fact]
    public void Stock_outgoing_cost_and_cumulative_share()
    {
        Assert.Equal(24000, StockMath.OutgoingCost(240000, 20, 2));
        Assert.Equal(3333, StockMath.OutgoingCost(10000, 3, 1));
        Assert.Equal(3334, StockMath.OutgoingCost(6667, 2, 1));
        Assert.Equal(3333, StockMath.OutgoingCost(3333, 1, 1));
        Assert.Equal(3333, StockMath.CumulativeShare(10000, 3, 0, 0, 1));
        Assert.Equal(3334, StockMath.CumulativeShare(10000, 3, 1, 3333, 1));
        Assert.Equal(3333, StockMath.CumulativeShare(10000, 3, 2, 6667, 1));
        Assert.Throws<BusinessRuleException>(() => StockMath.CumulativeShare(10000, 3, 3, 10000, 1));
    }

    [Fact]
    public void Service_balance()
    {
        var b = new ServiceBalance(120000, 90000);
        Assert.Equal(30000, b.RemainingKurus);
        Assert.Equal(0, b.OverpaidKurus);
        Assert.False(b.IsSettled);
        var unknown = new ServiceBalance(null, 40000);
        Assert.Null(unknown.RemainingKurus);
        Assert.False(unknown.IsSettled);
        var over = new ServiceBalance(45000, 60000);
        Assert.Equal(15000, over.OverpaidKurus);
    }

    [Fact]
    public void Status_table_matches_prd()
    {
        Assert.True(ServiceStatusRules.CanTransition(ServiceStatus.Accepted, ServiceStatus.Inspecting));
        Assert.False(ServiceStatusRules.CanTransition(ServiceStatus.Accepted, ServiceStatus.InRepair));
        Assert.True(ServiceStatusRules.CanTransition(ServiceStatus.ReadyForDelivery, ServiceStatus.Shipped));
        Assert.False(ServiceStatusRules.CanTransition(ServiceStatus.Delivered, ServiceStatus.InRepair));
        Assert.True(ServiceStatusRules.CanTransition(ServiceStatus.Shipped, ServiceStatus.ReadyForDelivery));
        Assert.Empty(ServiceStatusRules.NextStatuses(ServiceStatus.Delivered));
    }

    [Fact]
    public void Recovery_code_has_160_bits_and_normalizes()
    {
        var code = AuthService.GenerateRecoveryCode();
        Assert.Equal(32, AuthService.NormalizeRecoveryCode(code).Length);
        Assert.Equal(AuthService.NormalizeRecoveryCode(code), AuthService.NormalizeRecoveryCode(code.ToLowerInvariant().Replace("-", " ")));
        Assert.NotEqual(code, AuthService.GenerateRecoveryCode());
    }
}
