using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Windows.Input;

namespace Yoake.UI.Controls;

internal static class ContextIconStrip
{
    internal sealed record ActionItem(string Label,Geometry Icon,bool Enabled,Action Invoke);
    internal static ActionItem Command(string label,Geometry icon,ICommand command)
        =>new(label,icon,command.CanExecute(null),()=>{if(command.CanExecute(null))command.Execute(null);});
    internal static StackPanel Build(ContextMenu menu,IEnumerable<ActionItem> actions)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3,HorizontalAlignment=HorizontalAlignment.Center};
        foreach(var action in actions)
        {
            var button=new Button{Width=32,Height=29,MinWidth=0,MinHeight=0,Padding=new Thickness(3),IsEnabled=action.Enabled,
                HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
                Content=new PathIcon{Width=18,Height=18,Data=action.Icon}};
            Avalonia.Automation.AutomationProperties.SetName(button,action.Label);
            button.SetValue(ToolTip.ServiceEnabledProperty,true);
            ToolTip.SetTip(button,action.Label);
            button.Click+=(_,e)=>{e.Handled=true;menu.Close();action.Invoke();};
            row.Children.Add(button);
        }
        return row;
    }
}
