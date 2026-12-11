using System.Windows.Controls;

namespace NightSight.App.Views;

public partial class OverviewView : UserControl
{
    public OverviewView()
    {
        InitializeComponent();
        // Karusellen går bara när sidan syns, och stannar när musen är över den.
        IsVisibleChanged += (_, _) => Update();
        Carousel.MouseEnter += (_, _) => Update();
        Carousel.MouseLeave += (_, _) => Update();
    }

    private void Update()
    {
        if (DataContext is not ViewModels.OverviewViewModel vm) return;
        vm.Games.SetCarousel(IsVisible && !Carousel.IsMouseOver);
        if (IsVisible) _ = vm.Games.EnsureLoadedAsync();
    }
}

public partial class GamesView : UserControl
{
    public GamesView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && DataContext is ViewModels.GamesViewModel vm) _ = vm.EnsureLoadedAsync();
        };
    }
}

public partial class FindingsView : UserControl
{
    public FindingsView() => InitializeComponent();
}

public partial class AutoFixView : UserControl
{
    public AutoFixView() => InitializeComponent();
}

public partial class NotificationsView : UserControl
{
    public NotificationsView() => InitializeComponent();
}

public partial class HistoryView : UserControl
{
    public HistoryView() => InitializeComponent();
}

public partial class MonitorView : UserControl
{
    public MonitorView() => InitializeComponent();
}

public partial class NetworkView : UserControl
{
    public NetworkView() => InitializeComponent();
}

public partial class ToolsView : UserControl
{
    public ToolsView() => InitializeComponent();
}

public partial class HardwareView : UserControl
{
    public HardwareView() => InitializeComponent();
}

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();
}
