using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Yoake.Core.Subtitles;

namespace Yoake.UI;

public partial class MainWindow
{
    private const int GridMetadataColumnCount=10;
    private bool _gridLayoutQueued;
    private AssEvent? _gridTailLine;
    private double _gridTailHeight;
    private double _gridTailWidth;
    private bool _gridTailWrapped;

    // The margin belongs to the actual scrolling content, not the ListBox or
    // its data. Avalonia includes it in the physical extent while the existing
    // virtualizing items panel still realizes only real subtitle rows.
    private bool UpdateGridTrailingSpace()
    {
        if(SubtitleGridScroll() is not {} scroll ||
            scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault()?.Child is not ItemsPresenter presenter ||
            scroll.Viewport.Height<=0)return false;
        var rows=_model?.GridEvents;
        var last=rows is {Count:>0}?rows[rows.Count-1]:null;
        var wrapped=_model?.GridShowLineBreaks==true;
        if(!ReferenceEquals(last,_gridTailLine)||Math.Abs(_gridTailWidth-scroll.Viewport.Width)>.5||wrapped!=_gridTailWrapped)
        {
            _gridTailLine=last;_gridTailHeight=0;_gridTailWidth=scroll.Viewport.Width;_gridTailWrapped=wrapped;
        }
        var height=0d;
        if(last is not null)
        {
            // For wrapped rows, remember the actual final row height when it
            // is realized. For ordinary rows all heights are identical.
            var realized=SubtitleRows.GetVisualDescendants().OfType<ListBoxItem>();
            var item=wrapped?realized.FirstOrDefault(row=>ReferenceEquals(row.DataContext,last)&&row.Bounds.Height>0):realized.FirstOrDefault(row=>row.Bounds.Height>0);
            if(item is not null)_gridTailHeight=item.Bounds.Height;
            var fallback=Application.Current?.Resources.TryGetResource("YoakeUiGridRowHeight",null,out var value)==true&&value is double rowHeight?rowHeight:24;
            height=GridScrollPolicy.TrailingSpace(scroll.Viewport.Height,_gridTailHeight>0?_gridTailHeight:fallback);
        }
        var margin=presenter.Margin;
        if(Math.Abs(margin.Bottom-height)<.25)return false;
        presenter.Margin=new Thickness(margin.Left,margin.Top,margin.Right,height);
        return true;
    }

    private void QueueGridColumnLayout()
    {
        if(_gridLayoutQueued)return;
        _gridLayoutQueued=true;
        Dispatcher.UIThread.Post(()=>
        {
            _gridLayoutQueued=false;
            if(_model is null)return;
            var app=Application.Current;
            var size=app is not null&&app.Resources.TryGetResource("YoakeUiGridFontSizeSmall",null,out var value)&&value is double fontSize?fontSize:11;
            var family=app is not null&&app.Resources.TryGetResource("YoakeUiGridFontFamily",null,out var font)&&font is Avalonia.Media.FontFamily gridFont?gridFont:FontFamily;
            var probe=new TextBlock{FontFamily=family,FontSize=size};
            double Measure(string text)
            {
                probe.Text=text;
                probe.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                return probe.DesiredSize.Width;
            }
            var widths=SubtitleGridColumns.Calculate(_model.Events,Measure,Math.Max(.75,size/11),[]);
            for(var i=0;i<GridMetadataColumnCount;i++)
            {
                var width=new GridLength(widths[i]);
                if(ColumnHeader.ColumnDefinitions[i].Width!=width)ColumnHeader.ColumnDefinitions[i].Width=width;
            }
            foreach(var child in ColumnHeader.Children)
                if(Grid.GetColumn(child)<GridMetadataColumnCount)
                    child.IsVisible=widths[Grid.GetColumn(child)]>0;
            ApplyRowWidths();
        },DispatcherPriority.Background);
    }
}
