using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using OpenWish.Shared.Localization;

namespace OpenWish.Web.Client.Components.Shared;

/// <summary>Light, dark, or system theme choice, persisted by <c>theme.js</c>.</summary>
public partial class ThemeToggle
{
    private string? _preference;
    private DotNetObjectReference<ThemeToggle>? _dotNetRef;
    private bool _registered;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private static IReadOnlyList<(string Value, string Icon, string Label)> Options =>
    [
        ("light", "sun", UiText.Get("Web.ThemeLight")),
        ("dark", "moon-stars", UiText.Get("Web.ThemeDark")),
        ("system", "circle-half", UiText.Get("Web.ThemeSystem"))
    ];

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        try
        {
            _preference = await JS.InvokeAsync<string>("themeGetPreference");
        }
        catch (Exception)
        {
        }
        _dotNetRef = DotNetObjectReference.Create(this);
        try
        {
            await JS.InvokeVoidAsync("themeRegisterChangeHandler", _dotNetRef);
        }
        catch (Exception)
        {
        }
        _registered = true;
        StateHasChanged();
    }

    private async Task SelectAsync(string preference)
    {
        _preference = preference;
        try
        {
            _preference = await JS.InvokeAsync<string>("themeSetPreference", preference);
        }
        catch (JSException)
        {
            try
            {
                _preference = await JS.InvokeAsync<string>("themeGetPreference");
            }
            catch (Exception)
            {
            }
        }
    }

    [JSInvokable]
    public Task OnThemeChanged(string preference)
    {
        if (!string.Equals(_preference, preference, StringComparison.Ordinal))
        {
            _preference = preference;
            StateHasChanged();
        }

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_registered && _dotNetRef is not null)
        {
            try
            {
                await JS.InvokeVoidAsync("themeUnregisterChangeHandler", _dotNetRef);
            }
            catch (JSDisconnectedException)
            {
            }
        }

        _dotNetRef?.Dispose();
    }
}