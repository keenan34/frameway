using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Orientation=System.Windows.Controls.Orientation;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using KeyEventArgs=System.Windows.Input.KeyEventArgs;

namespace Frameway.UI;

// A small Windows 11 card for editing a line of text (a caption): Enter saves, Shift+Enter adds a line, Esc cancels.
sealed class TextPrompt:Window {
    readonly TextBox box;
    public string Value=>box.Text.Trim();
    public TextPrompt(IntPtr owner,string title,string detail,string text,System.Drawing.Rectangle area){
        WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;SizeToContent=SizeToContent.WidthAndHeight;WindowStartupLocation=WindowStartupLocation.Manual;
        new System.Windows.Interop.WindowInteropHelper(this).Owner=owner;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        var head=new TextBlock{Text=title,FontSize=18,FontWeight=FontWeights.SemiBold};
        head.SetResourceReference(TextBlock.ForegroundProperty,"TextPrimary");head.SetResourceReference(TextBlock.FontFamilyProperty,"FontDisplay");
        var sub=new TextBlock{Text=detail,FontSize=12,Margin=new Thickness(0,2,0,12)};
        sub.SetResourceReference(TextBlock.ForegroundProperty,"TextTertiary");sub.SetResourceReference(TextBlock.FontFamilyProperty,"FontText");
        box=new TextBox{Text=text,Width=440,MinHeight=64,AcceptsReturn=false,TextWrapping=TextWrapping.Wrap,FontSize=14,Padding=new Thickness(10,8,10,8),
            Background=new SolidColorBrush(Color.FromArgb(0x14,255,255,255)),Foreground=Brushes.White,CaretBrush=Brushes.White,
            BorderBrush=new SolidColorBrush(Color.FromArgb(0x30,255,255,255)),BorderThickness=new Thickness(1)};
        box.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter&&(Keyboard.Modifiers&ModifierKeys.Shift)!=0){int at=box.CaretIndex;box.Text=box.Text.Insert(at,"\n");box.CaretIndex=at+1;e.Handled=true;}
            else if(e.Key==Key.Enter){DialogResult=true;e.Handled=true;}
        };
        var cancel=new Button{Content="Cancel",Height=32,MinWidth=96,Margin=new Thickness(0,0,8,0)};cancel.SetResourceReference(StyleProperty,"Standard");
        var save=new Button{Content="Save",Height=32,MinWidth=96};save.SetResourceReference(StyleProperty,"AccentButton");
        cancel.Click+=(_,_)=>DialogResult=false;save.Click+=(_,_)=>DialogResult=true;
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,16,0,0)};
        buttons.Children.Add(cancel);buttons.Children.Add(save);
        var body=new StackPanel();body.Children.Add(head);body.Children.Add(sub);body.Children.Add(box);body.Children.Add(buttons);
        var card=new Border{CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),Padding=new Thickness(24,20,24,20),Child=body,Margin=new Thickness(24),
            Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=28,ShadowDepth=6,Direction=270,Opacity=0.45}};
        card.SetResourceReference(Border.BackgroundProperty,"Flyout");card.SetResourceReference(Border.BorderBrushProperty,"GlassStroke");
        Content=card;
        Loaded+=(_,_)=>{
            var dpi=VisualTreeHelper.GetDpi(this);
            Left=area.X/dpi.DpiScaleX+(area.Width/dpi.DpiScaleX-ActualWidth)/2;Top=area.Y/dpi.DpiScaleY+(area.Height/dpi.DpiScaleY-ActualHeight)/2;
            box.Focus();box.SelectAll();
        };
        KeyDown+=(_,e)=>{if(e.Key==Key.Escape)DialogResult=false;};
    }
}
