using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Eeid;

internal sealed record Swatch(string Label,string Color);
internal sealed record StyleCard(string Key,string Name,string Note,ImageSource Picture,string Card,string Ink,string Line,string Button);
internal sealed record ImageSlot(string Key,string Name,string State,ImageSource Picture,string Back,Stretch Fit,Thickness Inset,bool Own)
{
    public string Action=>Own?"Remove":"Replace…";
    public string Spoken=>$"{(Own?"Remove":"Replace")} {Name.ToLowerInvariant()}";
}

// Starting point for a theme: a style as designed, an assistant's reply or a brand file.
public partial class MainWindow
{
    BrandKit? ownBrand;
    BrandImages ownImages=new();
    (BrandKit Kit,BrandImages Images)? painted;
    string filledFile="";
    BrandReply? brandReply;

    bool Custom=>HarborStart.IsChecked!=true;
    string ChosenStyle=>(StyleList.SelectedItem as StyleCard)?.Key??"waves";
    internal ModernTheme Design()=>new(Custom && ownBrand!=null?ownBrand:BrandKit.For(ChosenStyle),ownImages);
    BrandRequest Request()=>new(BuildOrg.Text.Trim(),BuildSite.Text.Trim(),BuildAudience.Text.Trim(),(BuildTone.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content as string??"");

    void SetupBrandKit()
    {
        HarborStart.IsChecked=true;
        foreach(var box in new[]{BuildOrg,BuildSite,BuildAudience})box.TextChanged+=(_,_)=>DrawPrompt();
        BuildTone.SelectionChanged+=(_,_)=>DrawPrompt();
        AiReply.TextChanged+=(_,_)=>ReadBrand();
        BrandFile.TextChanged+=(_,_)=>ReadBrand();
        PaintDesign(ModernTheme.Sample);
    }

    // Brand details belong to one tenant. Offline edits carry into the first connection.
    void OwnTenant()
    {
        if(graph!=null && modernTenant!=null && modernTenant!=graph.Tenant.Id)
        {
            foreach(var box in new[]{ModernOrg,ModernHelp,ModernPrivacy,ModernTerms,BuildOrg,BuildSite,BuildAudience,AiReply,BrandFile})box.Clear();
            BuildTone.SelectedIndex=0;
            ownBrand=null;
            HarborStart.IsChecked=true;
            ownImages=new();
            StyleList.SelectedIndex=0;
        }
        if(graph!=null)modernTenant=graph.Tenant.Id;
        if(ModernOrg.Text=="" || graph!=null && ModernOrg.Text==OfflineName)ModernOrg.Text=graph?.Tenant.Name??OfflineName;
    }

    void ChooseStart()
    {
        modernReview=false;
        OwnTenant();
        FillStyles();
        BrandPage(BrandStart,"MODERN THEME    /    2 OF 4","Pick a look");
        StartingNote.Text="You can replace the background and logos with your own images on the next page. The sign-in box always follows your brand. Architectural, Editorial, Mid-century and Nature keep their own background colors.";
        DesignGo.Content="Continue   →";
    }

    void ChooseBuild()
    {
        modernReview=false;
        OwnTenant();
        bool ai=AiStart.IsChecked==true;
        BrandPage(BrandBuild,"MODERN THEME    /    2 OF 4   ·   BUILD YOUR OWN",ai?"Match your brand with an AI assistant":"Edit the brand file");
        AiSteps.Visibility=ai?Visibility.Visible:Visibility.Collapsed;
        FileSteps.Visibility=ai?Visibility.Collapsed:Visibility.Visible;
        if(BuildOrg.Text=="" && ModernOrg.Text!=OfflineName)BuildOrg.Text=ModernOrg.Text;
        if(!ai && (BrandFile.Text=="" || BrandFile.Text==filledFile))
        {
            // Colors someone chose stay. Colors that came with another style don't.
            bool chosen=ownBrand!=null && ownBrand with{Name=""}!=BrandKit.For(ownBrand.Style) with{Name=""};
            filledFile=BrandFile.Text=(chosen?ownBrand! with{Style=ChosenStyle}:BrandKit.For(ChosenStyle)).Write(Details());
        }
        else if(!ai)BrandFile.Text=System.Text.RegularExpressions.Regex.Replace(BrandFile.Text,@"(?m)^style:[^\r\n]*","style: "+ChosenStyle);
        DesignSave.Visibility=Visibility.Visible;
        DesignSave.Content="Save brand file…";
        DesignGo.Content="Use this design   →";
        PromptCopied.Text="";
        DrawPrompt();
        ReadBrand();
    }

    void DrawPrompt()
    {
        PromptText.Text=Request().Prompt();
        PromptCopied.Text="";
        if(BrandBuild.Visibility==Visibility.Visible)ReadBrand();
    }

    void CopyPrompt(object sender,RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(PromptText.Text.Replace("\n",Environment.NewLine));
            PromptCopied.Text="Copied. Attach your brand material, then paste.";
        }
        catch(System.Runtime.InteropServices.ExternalException){PromptCopied.Text="Clipboard unavailable. Copy the text below.";PromptView.IsExpanded=true;}
    }

    void ReadBrand()
    {
        if(BrandBuild.Visibility!=Visibility.Visible)return;
        bool ai=AiStart.IsChecked==true;
        var reply=BrandReply.Read(ai?AiReply.Text:BrandFile.Text,BuildOrg.Text.Trim()!=""?BuildOrg.Text.Trim():ModernOrg.Text.Trim(),ChosenStyle);
        var issue=reply.Kit==null?reply.Error:reply.Details.Issue();
        brandReply=reply.Kit==null || issue!=""?null:reply;
        DesignGo.IsEnabled=DesignSave.IsEnabled=brandReply!=null;
        BuildResult.Visibility=brandReply!=null?Visibility.Visible:Visibility.Collapsed;
        DesignMessage.Text=issue!=""?issue:reply.Kit==null?ai?"Paste the reply to see your colors.":"Add the five colors to continue.":"";
        if(brandReply==null)return;
        var theme=new ModernTheme(reply.Kit!,ownImages);
        PaintDesign(theme);
        Swatches.ItemsSource=theme.Swatches;
        BuildWords.Text=$"{reply.Kit!.Headline.Replace("{organization}",reply.Details.Organization)}\n{reply.Kit.Message.Replace("{organization}",reply.Details.Organization)}";
        BuildHint.Text=$"{reply.Kit.Hint}  ·  {reply.Kit.Help}";
        BuildChanges.Text=string.Join("\n",reply.Changes.Select(c=>"•  "+c).Concat(reply.Notes==""?[]:["Assistant's note: "+reply.Notes]));
        BuildChangesBox.Visibility=BuildChanges.Text==""?Visibility.Collapsed:Visibility.Visible;
    }

    void OpenBrandFile(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFileDialog{Filter="Brand file|*.txt|All files|*.*"};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            if(new FileInfo(picker.FileName).Length>20000){DesignMessage.Text="Choose a brand file saved by this app.";return;}
            BrandFile.Text=File.ReadAllText(picker.FileName);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){DesignMessage.Text="Could not read the file. Check access and try again.";}
    }

    void SaveBrandFile()
    {
        if(brandReply?.Kit is not {} kit)return;
        var picker=new SaveFileDialog{Filter="Brand file|*.txt",FileName="EEID-Brand.txt"};
        if(picker.ShowDialog(this)!=true)return;
        try{File.WriteAllText(picker.FileName,kit.Write(brandReply.Details));DesignMessage.Text="Saved to "+picker.FileName;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){DesignMessage.Text="Could not save the file. Check folder access.";}
    }

    void UseDesign()
    {
        if(Custom)
        {
            if(brandReply?.Kit is not {} kit)return;
            ownBrand=kit;
            StyleList.SelectedItem=StyleList.Items.OfType<StyleCard>().First(s=>s.Key==kit.Style);
            var details=brandReply.Details;
            ModernOrg.Text=details.Organization;
            ModernHelp.Text=details.Help;ModernPrivacy.Text=details.Privacy;ModernTerms.Text=details.Terms;
        }
        ChooseModern();
    }

    void DesignSource()
    {
        if(Custom)ChooseBuild();else ChooseStart();
    }

    // Drawn once, the first time someone opens the gallery.
    void FillStyles()
    {
        if(StyleList.Items.Count>0)return;
        StyleList.ItemsSource=SignInStyle.All.Select(s=>{
            var look=new ModernTheme(BrandKit.For(s.Key));
            return new StyleCard(s.Key,s.Name,s.Note,look.Thumbnail(false,360),s.Night?look.DarkCard:ModernTheme.LightCard,s.Night?look.DarkText:look.LightText,
                s.Night?look.DarkBorder:look.LightBorder,look.LightRamp[7]);
        }).ToArray();
        StyleList.SelectedIndex=0;
    }

    void PassWheel(object sender,System.Windows.Input.MouseWheelEventArgs e)
    {
        e.Handled=true;
        var view=SignInDialog.Visibility==Visibility.Visible?SignInScroll:DesignScroll;
        view.ScrollToVerticalOffset(view.VerticalOffset-e.Delta);
    }

    void PickImage(object sender,RoutedEventArgs e)
    {
        string key=(string)((System.Windows.Controls.Button)sender).Tag;
        bool photo=key is "background" or "backgroundDark";
        string path="";
        if(ImageSlots.Items.OfType<ImageSlot>().First(s=>s.Key==key).Own==false)
        {
            var picker=new OpenFileDialog{Filter=photo?"Photo|*.png;*.jpg;*.jpeg":"Logo image|*.png;*.jpg;*.jpeg"};
            if(picker.ShowDialog(this)!=true)return;
            path=picker.FileName;
        }
        try
        {
            SetImage(key,path);
            ModernChanged();
        }
        catch(InvalidDataException ex){DesignMessage.Text=ex.Message;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){DesignMessage.Text="Could not read the image. Check access and try again.";}
    }

    // An empty path returns that image to the style's own version.
    internal void SetImage(string key,string path)
    {
        BrandLogo? logo=null;BrandPhoto? photo=null;
        if(path!=""){if(key.StartsWith("background"))photo=BrandPhoto.Open(path);else logo=BrandLogo.Open(path);}
        ownImages=key switch{
            "background"=>ownImages with{Background=photo},
            "backgroundDark"=>ownImages with{BackgroundDark=photo},
            "logo"=>ownImages with{Logo=logo},
            "logoDark"=>ownImages with{LogoDark=logo},
            _=>ownImages with{Square=logo}};
        PaintDesign(Design());
    }

    static ImageSource Picture(byte[] data)
    {
        var image=System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(data),System.Windows.Media.Imaging.BitmapCreateOptions.None,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    void PaintDesign(ModernTheme theme)
    {
        void Set(string key,string color)=>DesignPanel.Resources[key]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        bool night=theme.Night;
        // Artwork depends on colors and images only, so typing in a text field doesn't redraw it.
        var key=(theme.Kit with{Headline="",Message="",Hint="",Help=""},ownImages);
        if(painted!=key)
        {
            painted=key;
            ImageSource light=theme.Thumbnail(false,480),dark=theme.Thumbnail(true,480);
            DesignPanel.Resources["BrandPanel"]=new ImageBrush(light){Stretch=Stretch.UniformToFill};
            DesignPanel.Resources["DarkPanel"]=new ImageBrush(dark){Stretch=Stretch.UniformToFill};
            ImageSlot Photo(string slot,string name,ImageSource image,bool own,string state)=>new(slot,name,own?"Yours":state,image,"#00FFFFFF",Stretch.UniformToFill,new(0),own);
            ImageSlot Logo(string slot,string name,byte[] data,bool own,string back,string state)=>new(slot,name,own?"Yours":state,Picture(data),back,Stretch.Uniform,new(10,14,10,14),own);
            var i=ownImages;
            ImageSlots.ItemsSource=new[]{
                Photo("background","Background",light,i.Background!=null,i.BackgroundDark!=null?"From dark":"From style"),
                Photo("backgroundDark","Dark background",dark,i.BackgroundDark!=null,i.Background!=null?"Dimmed":"From style"),
                Logo("logo","Logo",theme.Banner(false,2),i.Logo!=null,night?theme.DarkCard:"#F1F5F8","Lock icon"),
                Logo("logoDark","Dark logo",theme.Banner(true,2),i.LogoDark!=null,theme.DarkCard,i.Logo!=null?"Same logo":"Lock icon"),
                Logo("square","Square logo",theme.Square(),i.Square!=null,"#F1F5F8",i.Logo!=null?"Same logo":"Lock icon")};
        }
        Set("BrandCard",night?theme.DarkCard:ModernTheme.LightCard);
        Set("BrandButton",night?theme.DarkRamp[6]:theme.LightRamp[7]);Set("BrandLink",night?theme.DarkRamp[10]:theme.LightRamp[6]);
        Set("BrandInk",night?theme.DarkText:theme.LightText);Set("BrandMuted",night?theme.DarkMuted:theme.LightMuted);Set("BrandLine",night?theme.DarkBorder:theme.LightBorder);
        Set("DarkCard",theme.DarkCard);Set("DarkButton",theme.DarkRamp[6]);Set("DarkLink",theme.DarkRamp[10]);
        Set("DarkInk",theme.DarkText);Set("DarkMuted",theme.DarkMuted);Set("DarkLine",theme.DarkBorder);
        DesignPanel.Resources["BrandCorner"]=new CornerRadius(theme.CardRadius);
        DesignPanel.Resources["BrandControl"]=new CornerRadius(Math.Min(6,theme.ControlRadius));
        DesignPanel.Resources["BrandHintText"]=theme.Kit.Hint;
    }
}
