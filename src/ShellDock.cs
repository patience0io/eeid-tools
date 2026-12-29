using System.Windows;
using System.Windows.Controls;

namespace Eeid;

// The PowerShell panel. A pop-up locks the rest of the window. This panel stays usable when the pop-up runs a script in it.
internal sealed class ShellDock:DockPanel
{
    bool apart;

    static ShellDock()=>IsEnabledProperty.OverrideMetadata(typeof(ShellDock),new UIPropertyMetadata(true,null,
        (item,value)=>(bool)value && (((ShellDock)item).apart || (((ShellDock)item).Parent as UIElement)?.IsEnabled!=false)));

    internal bool Apart
    {
        get=>apart;
        set
        {
            if(apart==value)return;
            apart=value;
            CoerceValue(IsEnabledProperty);
        }
    }
}
