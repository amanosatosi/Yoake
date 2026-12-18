using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Windows.Input;

namespace Yoake.UI.Controls;

internal static class ContextIconStrip
{
    internal sealed record ActionItem(string Label,Geometry Icon,bool Enabled,Action Invoke,string? ColorIcon = null);
    internal static ActionItem Command(string label,Geometry icon,ICommand command,string? colorIcon = null)
        =>new(label,icon,command.CanExecute(null),()=>{if(command.CanExecute(null))command.Execute(null);},colorIcon);
    internal static StackPanel Build(ContextMenu menu,IEnumerable<ActionItem> actions)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3,HorizontalAlignment=HorizontalAlignment.Center};
        foreach(var action in actions)
        {
            var button=new Button{Width=32,Height=29,MinWidth=0,MinHeight=0,Padding=new Thickness(3),IsEnabled=action.Enabled,
                HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
                Content=action.ColorIcon is {} name ? new LayeredPathIcon{Width=18,Height=18,IconName=name} : new PathIcon{Width=18,Height=18,Data=action.Icon}};
            Avalonia.Automation.AutomationProperties.SetName(button,action.Label);
            button.SetValue(ToolTip.ServiceEnabledProperty,true);
            ToolTip.SetTip(button,action.Label);
            button.Click+=(_,e)=>{e.Handled=true;menu.Close();action.Invoke();};
            row.Children.Add(button);
        }
        return row;
    }
}
