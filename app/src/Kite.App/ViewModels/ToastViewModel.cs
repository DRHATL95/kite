using System.Windows.Input;
using Kite.App.Mvvm;

namespace Kite.App.ViewModels;

/// <summary>The app's one toast: a new one replaces the current and restarts the 6 s timer.</summary>
public sealed class ToastViewModel : ObservableObject
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMilliseconds(6000);

    private readonly Action<string>? _reveal;
    private readonly Func<TimeSpan, Task> _delay;
    private string? _text, _path;
    private bool _bad;
    private int _gen;

    /// <param name="reveal">Opens a saved file's folder (the "Reveal" action).</param>
    /// <param name="delay">The timer seam; Task.Delay in the app.</param>
    public ToastViewModel(Action<string>? reveal, Func<TimeSpan, Task>? delay = null)
    {
        _reveal = reveal;
        _delay = delay ?? Task.Delay;
        DismissCommand = new RelayCommand(Dismiss);
        RevealCommand = new RelayCommand(() => { if (_path is { } p) _reveal?.Invoke(p); });
    }

    public string? Text => _text;
    public bool IsVisible => _text is not null;
    public bool IsBad => _bad;
    public bool ShowReveal => _path is not null;
    public ICommand DismissCommand { get; }
    public ICommand RevealCommand { get; }

    public void Show(string text, string? path = null, bool bad = false)
    {
        Set(text, path, bad);
        _ = HideLater(++_gen);
    }

    public void Dismiss()
    {
        _gen++;
        Set(null, null, false);
    }

    private void Set(string? text, string? path, bool bad)
    {
        _text = text;
        _path = path;
        _bad = bad;
        Raise(string.Empty);
    }

    private async Task HideLater(int gen)
    {
        await _delay(Lifetime);
        if (gen == _gen) Dismiss();
    }
}
