using Microsoft.EntityFrameworkCore.Diagnostics;
using TeknikServis.Core.Abstractions;
using TeknikServis.Core.Application.Auth;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Devices;
using TeknikServis.Core.Application.Documents;
using TeknikServis.Core.Application.Excel;
using TeknikServis.Core.Application.Reports;
using TeknikServis.Core.Application.Sales;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Application.Settings;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Infrastructure.Backup;
using TeknikServis.Infrastructure.Data;
using TeknikServis.Infrastructure.Excel;
using TeknikServis.Infrastructure.Files;
using TeknikServis.Infrastructure.Pdf;

namespace TeknikServis.Infrastructure;

/// <summary>Uygulamanın kompozisyon kökü: masaüstü ve testler aynı bileşenleri kullanır.</summary>
public sealed class AppServices
{
    private AppServices(AppPaths paths, IClock clock, IInterceptor[] interceptors)
    {
        Paths = paths;
        Clock = clock;
        paths.EnsureCreated();
        DbFactory = new AppDbFactory(paths.DatabasePath, interceptors);
        Gate = new DataGate();
        var ctx = new AppContextServices(DbFactory, clock, Gate);
        Images = new ImageStorage(paths);
        DocumentFiles = new DocumentStorage(paths);
        State = new JsonAppStateStore(paths);
        Auth = new AuthService(new JsonAuthStore(paths), clock);
        Settings = new SettingsService(ctx, Images);
        Customers = new CustomerService(ctx);
        Devices = new DeviceService(ctx);
        Intake = new ServiceIntakeService(ctx, Images);
        ServiceQueries = new ServiceQueryService(ctx);
        Workflow = new ServiceWorkflowService(ctx, Images);
        Cash = new CashService(ctx);
        Stock = new StockService(ctx);
        Sales = new SaleService(ctx);
        Reports = new ReportService(ctx);
        Renderer = new MigraDocRenderer();
        Documents = new DocumentService(ctx, Renderer, DocumentFiles, Images);
        ExcelReader = new OpenXmlWorkbookReader();
        ExcelWriter = new OpenXmlWorkbookWriter();
        Import = new ImportService(ctx, ExcelReader);
        Export = new ExportService(ServiceQueries, Stock, Cash, Reports, ExcelWriter, clock);
        Backup = new BackupService(paths, DbFactory, Gate, State, clock);
    }

    public static AppServices Create(AppPaths paths, IClock? clock = null, params IInterceptor[] interceptors)
        => new(paths, clock ?? new SystemClock(), interceptors);

    public AppPaths Paths { get; }
    public IClock Clock { get; }
    public AppDbFactory DbFactory { get; }
    public DataGate Gate { get; }
    public ImageStorage Images { get; }
    public DocumentStorage DocumentFiles { get; }
    public IAppStateStore State { get; }
    public AuthService Auth { get; }
    public SettingsService Settings { get; }
    public CustomerService Customers { get; }
    public DeviceService Devices { get; }
    public ServiceIntakeService Intake { get; }
    public ServiceQueryService ServiceQueries { get; }
    public ServiceWorkflowService Workflow { get; }
    public CashService Cash { get; }
    public StockService Stock { get; }
    public SaleService Sales { get; }
    public ReportService Reports { get; }
    public MigraDocRenderer Renderer { get; }
    public DocumentService Documents { get; }
    public OpenXmlWorkbookReader ExcelReader { get; }
    public OpenXmlWorkbookWriter ExcelWriter { get; }
    public ImportService Import { get; }
    public ExportService Export { get; }
    public BackupService Backup { get; }

    /// <summary>Yarım kalmış geri yüklemeyi toparlar, veritabanını açar ve gerekiyorsa şemayı günceller.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        BackupService.RecoverInterruptedRestore(Paths);
        await DatabaseInitializer.InitializeAsync(Paths, DbFactory, ct);
    }
}
