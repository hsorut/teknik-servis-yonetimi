using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using TeknikServis.Core.Common;
using TeknikServis.Infrastructure;

namespace TeknikServis.Desktop.Infrastructure;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>Alan bazında hata iletileri. XAML'de <c>{Binding Errors[Alan]}</c> ile bağlanır.</summary>
public sealed class ErrorBag : INotifyPropertyChanged
{
    private readonly Dictionary<string, string> _errors = new(StringComparer.Ordinal);

    public event PropertyChangedEventHandler? PropertyChanged;

    public string? this[string key] => _errors.TryGetValue(key, out var v) ? v : null;

    public bool HasAny => _errors.Count > 0;

    public IReadOnlyDictionary<string, string> All => _errors;

    public void Set(string key, string message)
    {
        _errors[key] = message;
        Changed();
    }

    public void SetAll(IReadOnlyDictionary<string, string> errors)
    {
        _errors.Clear();
        foreach (var kv in errors) _errors[kv.Key] = kv.Value;
        Changed();
    }

    public void Clear()
    {
        if (_errors.Count == 0) return;
        _errors.Clear();
        Changed();
    }

    public void Clear(string key)
    {
        if (_errors.Remove(key)) Changed();
    }

    private void Changed()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasAny)));
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
}

/// <summary>
/// Asenkron komut. Çalışırken ikinci kez başlatılamaz (çift tıklama koruması, PRD §13.1); sonuçta yeniden etkinleşir.
/// </summary>
public sealed class AsyncCommand : ICommand, INotifyPropertyChanged
{
    private readonly Func<object?, Task> _execute;
    private readonly Func<object?, bool>? _canExecute;
    private bool _isRunning;

    public AsyncCommand(Func<Task> execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public AsyncCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private event EventHandler? LocalCanExecuteChanged;

    public event EventHandler? CanExecuteChanged
    {
        add
        {
            CommandManager.RequerySuggested += value;
            LocalCanExecuteChanged += value;
        }
        remove
        {
            CommandManager.RequerySuggested -= value;
            LocalCanExecuteChanged -= value;
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            _isRunning = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRunning)));
            LocalCanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool CanExecute(object? parameter) => !_isRunning && (_canExecute?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        IsRunning = true;
        try
        {
            await _execute(parameter);
        }
        catch (Exception ex)
        {
            AppLog.Error("Komut çalıştırılırken beklenmeyen hata", ex);
            Dialogs.Error("Beklenmeyen bir hata oluştu. İşlem tamamlanmadı; ayrıntı günlüğe yazıldı.");
        }
        finally
        {
            IsRunning = false;
        }
    }
}

/// <summary>Ekran ve iletişim kutusu modellerinin temeli: hata gösterimi, meşgul durumu, odak isteği.</summary>
public abstract class ViewModelBase : ObservableObject
{
    private string? _errorBanner;
    private string? _infoBanner;
    private bool _isBusy;
    private string? _busyText;

    public ErrorBag Errors { get; } = new();

    /// <summary>Alana bağlı olmayan, kullanıcının düzeltebileceği hata iletisi.</summary>
    public string? ErrorBanner
    {
        get => _errorBanner;
        set => Set(ref _errorBanner, value);
    }

    public string? InfoBanner
    {
        get => _infoBanner;
        set => Set(ref _infoBanner, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        protected set => Set(ref _isBusy, value);
    }

    public string? BusyText
    {
        get => _busyText;
        protected set => Set(ref _busyText, value);
    }

    public event Action<string>? FocusRequested;

    protected void RequestFocus(string key) => FocusRequested?.Invoke(key);

    protected void ClearErrors()
    {
        Errors.Clear();
        ErrorBanner = null;
    }

    /// <summary>
    /// İşlemi çalıştırır; iş kuralı hatasını ilgili alanda veya bantta, teknik hatayı ayrı bir iletiyle gösterir.
    /// Kullanıcının girdiği alanlar formda kalır. Başarıda true döner.
    /// </summary>
    protected async Task<bool> RunAsync(Func<Task> action, string? busyText = null, bool clearErrors = true)
    {
        if (clearErrors) ClearErrors();
        IsBusy = true;
        BusyText = busyText;
        try
        {
            await action();
            return true;
        }
        catch (ValidationFailedException vex)
        {
            ShowValidation(vex.Errors);
            return false;
        }
        catch (BusinessRuleException bex)
        {
            if (bex.Field is not null && MapsToField(bex.Field))
            {
                Errors.Set(bex.Field, bex.Message);
                RequestFocus(bex.Field);
            }
            ErrorBanner = bex.Message;
            OnBusinessError(bex);
            return false;
        }
        catch (OperationCanceledException)
        {
            ErrorBanner = "İşlem iptal edildi; değişiklik kaydedilmedi.";
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Error($"{GetType().Name} işlemi başarısız", ex);
            ErrorBanner = "Teknik bir hata oluştu ve işlem kaydedilmedi. Lütfen tekrar deneyin; sorun sürerse ayrıntı günlük klasöründedir.";
            return false;
        }
        finally
        {
            IsBusy = false;
            BusyText = null;
        }
    }

    protected void ShowValidation(IReadOnlyDictionary<string, string> errors)
    {
        Errors.SetAll(errors);
        var first = errors.Keys.FirstOrDefault();
        ErrorBanner = errors.Count == 1 ? errors.First().Value : $"Formda {errors.Count} alan düzeltilmeli. İlk hata: {errors.First().Value}";
        if (first is not null) RequestFocus(first);
    }

    /// <summary>Alt sınıflar, servis katmanı alan adlarını kendi alanlarıyla eşleyebilir.</summary>
    protected virtual bool MapsToField(string field) => true;

    protected virtual void OnBusinessError(BusinessRuleException ex) { }
}

public abstract class PageViewModel : ViewModelBase
{
    public abstract string Title { get; }

    /// <summary>Sol menüde hangi bölümün seçili görüneceği.</summary>
    public virtual NavSection Section => NavSection.Dashboard;

    public bool CanGoBack { get; internal set; }

    public virtual Task LoadAsync() => Task.CompletedTask;

    /// <summary>Kaydedilmemiş değişiklik var mı (ayrılmadan önce sorulur).</summary>
    public virtual bool IsDirty => false;
}

public enum NavSection
{
    Dashboard,
    Services,
    Customers,
    Stock,
    Sales,
    Cash,
    Settings,
}

/// <summary>Sayfalı liste yardımcısı (50 satır; arama/filtre değişince ilk sayfaya döner).</summary>
public sealed class PagedCollection<T> : ObservableObject
{
    private int _page = 1;
    private int _pageCount = 1;
    private int _total;

    public ObservableCollection<T> Items { get; } = new();

    public int Page { get => _page; private set => Set(ref _page, value); }
    public int PageCount { get => _pageCount; private set => Set(ref _pageCount, value); }
    public int Total { get => _total; private set => Set(ref _total, value); }
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < PageCount;
    public string Summary => Total == 0 ? "Kayıt yok" : $"{Total:N0} kayıt · Sayfa {Page} / {PageCount}";
    public bool IsEmpty => Total == 0;

    public void Apply(PagedResult<T> result)
    {
        Items.Clear();
        foreach (var i in result.Items) Items.Add(i);
        Page = result.Page;
        PageCount = result.PageCount;
        Total = result.TotalCount;
        Raise(nameof(HasPrevious));
        Raise(nameof(HasNext));
        Raise(nameof(Summary));
        Raise(nameof(IsEmpty));
    }
}
