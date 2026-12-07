using Fuju;
using Fuju.Theming;
using static Fuju.UI;

namespace Showcase;

[Main]
public sealed class ShowcaseApp : App
{
    public ShowcaseApp() => AppTheme.Mode = ThemeMode.Light;

    protected override Window MainWindow() => Window("Showcase", new Size(1040, 720), () => new ShowcaseShell());
}
