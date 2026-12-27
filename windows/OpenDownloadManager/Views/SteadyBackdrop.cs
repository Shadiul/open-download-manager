using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace OpenDownloadManager.Views;

/// <summary>
/// The chosen window material, always drawn as for the active window. The stock ones fade in from
/// the inactive colour every time a window gets the focus, which shows in a flyout that has just opened.
/// </summary>
public sealed class SteadyBackdrop(string material) : SystemBackdrop
{
    private ISystemBackdropControllerWithTargets? _controller;
    private SystemBackdropConfiguration? _configuration;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        var usual = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
        _configuration = new SystemBackdropConfiguration { IsInputActive = true, Theme = usual.Theme, IsHighContrast = usual.IsHighContrast };
        _controller = material switch
        {
            "acrylic" => new DesktopAcrylicController(),
            "micaAlt" => new MicaController { Kind = MicaKind.BaseAlt },
            _ => new MicaController(),
        };
        _controller.SetSystemBackdropConfiguration(_configuration);
        _controller.AddSystemBackdropTarget(target);
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        if (_configuration is null) return;
        var usual = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
        _configuration.Theme = usual.Theme;
        _configuration.IsHighContrast = usual.IsHighContrast;
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        _controller?.RemoveSystemBackdropTarget(target);
        _controller?.Dispose();
        _controller = null;
        _configuration = null;
    }
}
