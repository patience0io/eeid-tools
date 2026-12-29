using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eeid;
using Eeid.Archive;

// Modernized UX setting, sample theme and app-to-flow changes against a simulated tenant.
internal sealed class ModernChecks:HttpMessageHandler
{
    readonly Guid tenant=Guid.NewGuid(),client=Guid.NewGuid(),theme=Guid.NewGuid();
    readonly FlowLink first=new(Guid.NewGuid(),"Password"),second=new(Guid.NewGuid(),"One-time code");
    readonly HashSet<(Guid flow,string app)> links=[];
    readonly List<string> writes=[];
    bool? modern=false;
    bool gone;
    int refusePatch,failStyling,rejectLinks,lagLanguage,lagFiles;
    bool refuseTheme;
    bool themeExists,otherLanguage,noThemes=true,full,pair;
    // Theme links: one record per theme. A write can fail, or land without an answer.
    readonly List<(string id,string theme,List<string> apps)> looks=[];
    string rejectTheme="";
    int rejectLooks,rejectCode=400;
    bool loseAnswer;
    readonly List<string> bodies=[];
    Guid rejectFlow;
    readonly Dictionary<string,(string type,byte[] data)> uploads=[];
    JsonObject? localization;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        HttpResponseMessage Json(object value)=>new(){Content=JsonContent.Create(value)};
        HttpResponseMessage Code(int code)=>new((HttpStatusCode)code);
        string path=request.RequestUri!.AbsolutePath,themes=$"/beta/organization/{tenant}/branding/themes";
        if(request.Method!=HttpMethod.Get)writes.Add(request.Method+" "+path);
        if(path=="/v1.0/organization")return Json(new{value=new[]{new{id=tenant,displayName="Pilot",tenantType="CIAM",verifiedDomains=new[]{new{isDefault=true,name="pilot.example"}}}}});
        if(path==$"/beta/organization/{tenant}")
        {
            if(request.Method==HttpMethod.Get)return modern==null?gone?Code(404):Json(new{id=tenant}):Json(new{isFluentBrandingEnabled=modern});
            if(refusePatch>0)return Code(refusePatch);
            var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            if(body.Count!=1)throw new Exception("Only the preview setting may change");
            modern=body["isFluentBrandingEnabled"]!.GetValue<bool>();
            return Code(204);
        }
        const string listeners="/beta/identity/authenticationEventListeners";
        if(path==listeners && request.Method==HttpMethod.Get)return Json(new{value=looks.Select(l=>new{id=l.id,handler=new{brandingTheme=new{id=l.theme}},conditions=new{applications=new{includeApplications=l.apps.Select(a=>new{appId=a})}}})});
        if(path.StartsWith(listeners) && request.Method!=HttpMethod.Get)
        {
            var body=request.Content==null?null:JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))!;
            if(body!=null)bodies.Add(body.ToJsonString());
            var look=looks.FirstOrDefault(l=>path.StartsWith($"{listeners}/{l.id}/conditions/applications/includeApplications"));
            if(request.Method==HttpMethod.Delete)return look.apps?.Remove(path.Split('/').Last())==true?Code(204):Code(404);
            string wanted=look.theme??body!["handler"]!["brandingTheme"]!["id"]!.ToString(),added=(body!["appId"]??body["conditions"]!["applications"]!["includeApplications"]![0]!["appId"])!.ToString();
            if(looks.Any(l=>l.apps.Contains(added)) || wanted==rejectTheme && rejectLooks-->0)return Code(rejectCode);
            if(look.apps!=null)look.apps.Add(added);
            else if(looks.Any(l=>l.theme==wanted))return Code(400);
            else looks.Add((Guid.NewGuid().ToString(),wanted,[added]));
            if(loseAnswer){loseAnswer=false;return Code(504);}
            return new(HttpStatusCode.Created){Content=JsonContent.Create(new{appId=added})};
        }
        string root="/v1.0/identity/authenticationEventsFlows";
        if(path==root)return Json(new{value=new[]{first,second}.Select(f=>new Dictionary<string,object>{["id"]=f.Id,["displayName"]=f.Name,["@odata.type"]=Snapshot.FlowType})});
        foreach(var flow in new[]{first.Id,second.Id})
        {
            string apps=$"{root}/{flow}/conditions/applications/includeApplications";
            if(path==apps && request.Method==HttpMethod.Get)return Json(new{value=links.Where(l=>l.flow==flow).Select(l=>new{appId=l.app})});
            if(path==apps && request.Method==HttpMethod.Post)
            {
                var app=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!["appId"]!.ToString();
                if(links.Any(l=>l.app==app) || flow==rejectFlow && rejectLinks-->0)return Code(400);
                links.Add((flow,app));
                return new(HttpStatusCode.Created){Content=JsonContent.Create(new{appId=app})};
            }
            if(path.StartsWith(apps+"/") && request.Method==HttpMethod.Delete)return links.Remove((flow,path[(apps.Length+1)..]))?Code(204):Code(404);
        }
        if(path=="/v1.0/applications/"+client)return Json(new{id=client,appId=client,displayName="Portal"});
        if(path==themes && request.Method==HttpMethod.Get)return noThemes?Code(404):pair?Json(new{value=new[]{new{id=theme,name="Day"},new{id=tenant,name="Night"}}}):full?Json(new{value=Enumerable.Range(1,5).Select(i=>new{id=Guid.NewGuid(),name="Theme "+i,isDefaultTheme=i==1})}):Json(new{value=themeExists?new object[]{new{id=theme,name=new ThemeTarget("Portal",client,client).ThemeName,isDefaultTheme=false}}:[]});
        if(path==themes)
        {
            if(refuseTheme || JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject().Count!=1)
            {
                var refusal=new HttpResponseMessage(HttpStatusCode.NotFound){Content=JsonContent.Create(new{error=new{code="Request_ResourceNotFound",message=$"Resource {theme} was not found in {tenant}."}})};
                refusal.Headers.Add("request-id",client.ToString());
                return refusal;
            }
            var sent=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            return Json(new{id=theme,name=sent["name"]!.ToString(),isDefaultTheme=false});
        }
        if(path==$"{themes}/{theme}/localizations")
        {
            if(request.Method==HttpMethod.Get)return Json(new{value=otherLanguage?new object[]{new{locale="en-US"}}:[]});
            if(request.Headers.GetValues("Accept-Language").Single()!="0")throw new Exception("Theme settings belong to every language");
            if(lagLanguage-->0)return Code(404);
            localization=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            if(localization.ContainsKey("locale"))throw new Exception("Locale belongs in the header");
            return new(HttpStatusCode.Created){Content=JsonContent.Create(new{locale="0"})};
        }
        if(path.StartsWith($"{themes}/{theme}/localizations/0/") && request.Method==HttpMethod.Put)
        {
            string part=path.Split('/').Last();
            if(lagFiles-->0)return Code(404);
            if(failStyling>0 && part=="designTokens")return Code(failStyling);
            uploads[part]=(request.Content!.Headers.ContentType!.MediaType!,await request.Content.ReadAsByteArrayAsync(ct));
            return Code(204);
        }
        throw new Exception("Unexpected request "+request.Method+" "+path);
    }

    static double Contrast(string a,string b)
    {
        static double Light(string hex)
        {
            double Channel(int at){double v=Convert.ToInt32(hex.Substring(at,2),16)/255d;return v<=.03928?v/12.92:Math.Pow((v+.055)/1.055,2.4);}
            return .2126*Channel(1)+.7152*Channel(3)+.0722*Channel(5);
        }
        double x=Light(a),y=Light(b);
        return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }

    internal static async Task Run(Action<bool,string> check)
    {
        using var h=new ModernChecks();
        using var http=new HttpClient(h);
        List<string> scopes=[];
        var g=new Graph(http,_=>Task.FromResult("mock"),h.tenant){LinkWait=TimeSpan.Zero,ThemeWait=TimeSpan.Zero};
        async Task<string> Fails(Func<Task> action)
        {
            try{await action();}catch(InvalidDataException e){return e.Message;}
            throw new Exception("Expected a refusal");
        }

        check(await g.ReadModernUx(default)==false && h.writes.Count==0,"Read the modernized UX setting without writes");
        await g.SetModernUx(false,default);
        check(h.writes.Count==0,"Setting already in effect sends nothing");
        await g.SetModernUx(true,default);
        check(h.modern==true && h.writes.Single()==$"PATCH /beta/organization/{h.tenant}","Turn on changes only the preview setting and reads it back");
        await g.SetModernUx(false,default);
        check(h.modern==false && h.writes.Count==2,"Turn off restores the current experience");
        h.refusePatch=403;
        try{await g.SetModernUx(true,default);throw new Exception("Refusal hidden");}
        catch(GraphError e){check(e.Status==403 && h.modern==false,"Refused preview change is reported");}
        h.refusePatch=0;
        h.modern=null;
        h.writes.Clear();
        check((await Fails(()=>g.SetModernUx(true,default))).Contains("Entra") && h.writes.Count==0,"Missing setting blocks the change and points to Entra");
        h.gone=true;
        check(await g.ReadModernUx(default)==null && (await Fails(()=>g.SetModernUx(true,default))).Contains("Entra") && h.writes.Count==0,"A 404 for the setting counts as missing, not as an error");
        h.gone=false;

        FlowMove Move(FlowLink? from,FlowLink? to)=>new(h.tenant,h.client,"Portal",from,to);
        string app=h.client.ToString();
        await g.MoveFlow(Move(null,h.first),default);
        check(h.links.SetEquals([(h.first.Id,app)]) && h.writes.Count==1,"Assign an app to its first user flow");
        h.writes.Clear();
        h.rejectFlow=h.second.Id;h.rejectLinks=2;
        await g.MoveFlow(Move(h.first,h.second),default);
        check(h.links.SetEquals([(h.second.Id,app)]) && h.writes[0].StartsWith("DELETE") && h.writes.Count==4,"Switch removes the old link first and waits for the new one");
        h.writes.Clear();
        check((await Fails(()=>g.MoveFlow(Move(h.first,null),default))).Contains("changed") && h.writes.Count==0,"Stale flow assignment blocks the change");
        check((await Fails(()=>g.MoveFlow(Move(h.second,h.first with{Name="Old name"}),default))).Contains("renamed") && h.writes.Count==0,"Renamed target flow blocks the change");
        h.rejectFlow=h.first.Id;h.rejectLinks=99;
        check((await Fails(()=>g.MoveFlow(Move(h.second,h.first),default))).Contains("was restored") && h.links.SetEquals([(h.second.Id,app)]),"Failed switch restores the original flow");
        h.rejectLinks=0;
        await g.MoveFlow(Move(h.second,null),default);
        check(h.links.Count==0,"Remove an app from its user flow");
        check((await Fails(()=>g.MoveFlow(Move(null,h.first) with{Tenant=Guid.NewGuid()},default))).Contains("Tenant"),"Flow change is bound to the reviewed tenant");

        await CheckThemeLinks(check,h,g,Fails);

        var sample=ModernTheme.Sample;
        using var styling=JsonDocument.Parse(sample.Tokens());
        check(new[]{"lightTheme","darkTheme"}.All(mode=>styling.RootElement.GetProperty(mode).GetProperty("themeColorRamp").EnumerateObject()
            .Select(p=>p.Name).SequenceEqual(Enumerable.Range(1,16).Select(i=>(i*10).ToString()))),"Sample styling supplies all 16 color stops for both modes");
        
        static bool Readable(ModernTheme t)
        {
            string L(int stop)=>t.LightRamp[stop/10-1];
            string D(int stop)=>t.DarkRamp[stop/10-1];
            return new[]{80,70,40}.All(s=>Contrast(L(s),"#FFFFFF")>=4.5 && Contrast(D(s),"#FFFFFF")>=4.5) && Contrast(L(70),ModernTheme.LightCard)>=4.5 && Contrast(D(100),t.DarkCard)>=4.5 &&
                Contrast(L(70),t.LightPage)>=4.5 && Contrast(t.LightText,t.LightPage)>=7 && Contrast(t.LightMuted,t.LightPage)>=4.5 && Contrast(t.LightMuted,ModernTheme.LightCard)>=4.5 &&
                Contrast(t.DarkText,t.DarkCard)>=7 && Contrast(t.DarkMuted,t.DarkCard)>=4.5 && Contrast(t.DarkMuted,t.DarkPage)>=4.5 && Contrast(t.LightBorder,ModernTheme.LightCard)>=3 && Contrast(t.DarkBorder,t.DarkCard)>=3 &&
                Contrast("#FFFFFF",t.PanelEnd)>=4.5 && Contrast(t.PanelText,t.PanelStart)>=4.5 && Contrast(t.PanelText,t.PanelMid)>=4.5 && Contrast(t.PanelText,t.PanelEnd)>=4.5 &&
                t.LightRamp.Concat(t.DarkRamp).All(h=>System.Text.RegularExpressions.Regex.IsMatch(h,"^#[0-9A-F]{6}$")) &&
                Enumerable.Range(1,15).All(i=>Shade.Lum(t.LightRamp[i])>=Shade.Lum(t.LightRamp[i-1]) && Shade.Lum(t.DarkRamp[i])>=Shade.Lum(t.DarkRamp[i-1]));
        }
        check(SignInStyle.All.All(x=>Readable(new(BrandKit.For(x.Key)))) && Readable(sample) && sample.Adjusted.Length==0 && sample.LightRamp[7]=="#136C68" && sample.PanelStart=="#0B2F3A","Every style stays readable and Modern waves keeps its exact colors");
        // Any reply must give a usable page, including bright, black, white and gray brands.
        string[] hues=["#000000","#FFFFFF","#808080","#FFE600","#00FF00","#FF0000","#0000FF","#FF6A13","#7A3EF0","#E91E63","#00B5E2","#012169"];
        var random=new Random(7);
        string Any()=>$"#{random.Next(0x1000000):X6}";
        var brands=hues.Select(h=>BrandKit.Harbor with{Button=h,PanelStart=h,PanelEnd=h,Page=h,Text=h}).Concat(Enumerable.Range(0,400).Select(_=>
            BrandKit.Harbor with{Button=Any(),PanelStart=Any(),PanelEnd=Any(),Page=Any(),Text=Any()})).ToArray();
        var poor=brands.Where(k=>!Readable(new(k))).ToArray();
        check(poor.Length==0,"Every brand palette stays readable in light and dark modes "+string.Join(" ",poor.Take(3).Select(k=>k.Button+k.PanelStart+k.PanelEnd+k.Page+k.Text)));
        var target=new ThemeTarget("Portal",h.client,h.client);
        h.refuseTheme=true;h.writes.Clear();
        var refused=await Fails(()=>g.CreateModernTheme(sample,new("Contoso"),target,default));
        check(refused.Contains("POST branding/themes") && refused.Contains("Request_ResourceNotFound") && refused.Contains("was not found in (tenant)") && refused.Contains("Request ID "+h.client) &&
            !refused.Contains(h.tenant.ToString()) && h.writes.Count==1,"A refused theme shows Graph's own answer without the tenant ID and sends nothing else");
        h.refuseTheme=false;
        h.writes.Clear();
        var details=new BrandDetails("Fabrikam & Co <Care>","https://help.example/a?b=1&c=2","https://privacy.example");
        check((await g.CreateModernTheme(sample,details,target,default)).Length==0 && h.uploads.Keys.Order().SequenceEqual(["backgroundImage","backgroundImageDark","bannerLogo","bannerLogoDark","designTokens","squareLogo","squareLogoDark"]) &&
            System.Text.Encoding.UTF8.GetString(h.uploads["designTokens"].data)==sample.Tokens() && h.uploads["designTokens"].type=="application/json" &&
            h.writes.Count==9 && h.writes.All(w=>w.Contains("/beta/") && w.Contains("/themes")),"Modern theme is created by name only, then adds shared settings, light and dark images and styling");
        check(h.localization!["privacyAndCookies"]!["customUrl"]!.ToString()==details.Privacy && h.localization["termsOfUse"]!["isHidden"]!.GetValue<bool>() &&
            h.localization["loginPageLayoutConfiguration"]!["isFooterShown"]!.GetValue<bool>(),"Footer shows supplied links and hides the rest");
        h.noThemes=false;h.full=true;h.writes.Clear();
        check((await Fails(()=>g.CreateModernTheme(sample,details,target,default))).Contains("five themes") && h.writes.Count==0,"A sixth theme is refused before anything is sent");
        h.full=false;
        int Created()=>h.writes.Count(w=>w.EndsWith("/branding/themes"));
        h.lagLanguage=3;h.lagFiles=2;h.writes.Clear();
        check((await g.CreateModernTheme(sample,details,target,default)).Length==0 && Created()==1,"A new theme that Graph can't find yet is retried without creating another");
        h.lagLanguage=99;h.writes.Clear();
        check((await Fails(()=>g.CreateModernTheme(sample,details,target,default))).Contains("same theme") && Created()==1 && h.writes.Count==7,"A theme that stays hidden stops with a clear next step");
        h.lagLanguage=0;h.themeExists=true;h.writes.Clear();
        check((await g.CreateModernTheme(sample,details,target,default)).Length==0 && Created()==0 && h.writes.Count==8,"Try again finishes the theme that was already created");
        h.otherLanguage=true;h.writes.Clear();
        check((await Fails(()=>g.CreateModernTheme(sample,details,target,default))).Contains("already exists") && h.writes.Count==0,"A finished theme with the same name is never changed");
        h.themeExists=h.otherLanguage=false;
        h.failStyling=400;
        check((await g.CreateModernTheme(sample,details,target,default)).SequenceEqual(["styling (HTTP 400)"]),"Rejected styling is named after the theme exists");
        var writes=h.writes.Count;
        check((await Fails(()=>g.CreateModernTheme(sample,details with{Help="javascript:alert(1)"},target,default))).Contains("https") && h.writes.Count==writes,"Unsafe links are blocked before any write");
        string page=sample.Page(details);
        check(page.Split("id=\"sisuBox\"").Length==2 && page.Contains("<div id=\"sisuBox\"></div>") && page.IndexOf("id=\"sisuBox\"")>page.IndexOf("</head>"),"Custom page has one empty sign-in container in the body");
        check(!page.Contains("<script") && !page.Contains("{{") && !System.Text.RegularExpressions.Regex.IsMatch(page,"(src=|url\\(|@import)") && !page.Contains(" style=\""),"Custom page needs no scripts or outside files");
        check(page.Contains("Fabrikam &amp; Co &lt;Care&gt;") && !page.Contains("<Care>") && page.Contains("https://help.example/a?b=1&amp;c=2") && !page.Contains("Terms of use"),"Custom page encodes names and omits empty links");
        check(sample.Page(new("{{LINKS}}")).Contains("<span>{{LINKS}}</span>"),"Names that look like placeholders stay as text");
        System.Windows.Media.Imaging.BitmapFrame Image(byte[] data)=>System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(data));
        var background=Image(h.uploads["backgroundImage"].data);
        var banner=Image(h.uploads["bannerLogo"].data);
        check(background.PixelWidth==1920 && background.PixelHeight==1080 && h.uploads["backgroundImage"].data.Length<300*1024 && h.uploads["backgroundImageDark"].data.Length<300*1024 && banner.PixelHeight==36 && banner.PixelWidth<=245 &&
            sample.Square().Length<10*1024,"Images meet the Entra size limits");
        await CheckBrand(check,Image);
        await CheckDomain(check);
        var temp=Directory.CreateTempSubdirectory("eeid-kit-").FullName;
        try
        {
            string png=Path.Combine(temp,"logo.png"),jpg=Path.Combine(temp,"logo.jpg"),junk=Path.Combine(temp,"junk.png");
            File.WriteAllBytes(png,sample.Square());
            File.WriteAllBytes(jpg,sample.Background(false));
            File.WriteAllText(junk,"not an image");
            check(BrandLogo.Open(png).Transparent && !BrandLogo.Open(jpg).Transparent && (await Fails(()=>{BrandLogo.Open(junk);return Task.CompletedTask;})).Contains("PNG or JPEG"),"Logo files open and other files are refused");
            var photo=BrandPhoto.Open(jpg);
            check((await Fails(()=>{BrandPhoto.Open(png);return Task.CompletedTask;})).Contains("1280") && (await Fails(()=>{BrandPhoto.Open(junk);return Task.CompletedTask;})).Contains("PNG or JPEG"),"Small or unreadable photos are refused");
            var own=new ModernTheme(BrandKit.Harbor,new(Background:photo));
            check(!own.SidePanel && own.Background(false)==photo.Data && own.Background(true).Length is >1000 and <300*1024 && !own.Background(true).SequenceEqual(photo.Data) && own.Page(details).Contains("class=\"frame\"") && own.Page(details).Contains("url(\"data:image/jpeg") && System.Text.Encoding.UTF8.GetByteCount(own.Page(details))<=25*1024,
                "Own photo is used as is in light mode, dimmed in dark mode and never sits behind text");
            var noise=new byte[2400*1700*4];
            new Random(3).NextBytes(noise);
            var busy=BrandPhoto.From(System.Windows.Media.Imaging.BitmapSource.Create(2400,1700,96,96,System.Windows.Media.PixelFormats.Bgr32,null,noise,2400*4));
            check(busy.Data.Length<300*1024,"Even a very detailed photo fits the Entra limit");
            foreach(var file in new[]{png,jpg,junk})File.Delete(file);
            string one=sample.SaveKit(temp,details),two=sample.SaveKit(temp,details);
            check(one!=two && Directory.GetFiles(one).Length==8 && BrandReply.Read(File.ReadAllText(Path.Combine(one,"brand.txt")),"").Error=="" && File.ReadAllText(Path.Combine(one,"sign-in-page.html"))==page,"Saving again never overwrites earlier files");
            if(Environment.GetCommandLineArgs().Contains("--render"))
            {
                File.WriteAllText("harbor-preview.html",sample.PagePreview(new("Northwind Harbor","https://help.example","https://privacy.example","https://terms.example")));
                var member=BrandReply.Read(Reply,"").Kit!;
                BrandDetails northwind=new("Northwind Harbor","https://help.example","https://privacy.example","https://terms.example");
                foreach(var style in SignInStyle.All)
                {
                    var look=new ModernTheme(BrandKit.For(style.Key));
                    File.WriteAllText($"style-{style.Key}.html",look.PagePreview(northwind));
                    foreach(bool dark in new[]{false,true})File.WriteAllBytes($"style-{style.Key}-{(dark?"dark":"light")}.jpg",look.Background(dark));
                }
                File.WriteAllText("brand-preview.html",new ModernTheme(member with{Style="architecture"},new(TestLogo(false))).PagePreview(northwind));
            }
        }
        finally{Directory.Delete(temp,true);}
        check(target.ThemeName.StartsWith("EEID modern - Portal"),"A theme is named after its app");
        check(SignInDesign.IsModern(JsonNode.Parse("{\"designTokensRelativeUrl\":\"x\"}")!) && !SignInDesign.IsModern(JsonNode.Parse("{\"designTokensRelativeUrl\":null,\"squareLogoDark\":\"x\"}")!),
            "Only modern settings mark a theme as modern");
    }

    const string Reply="""
        Sure! Here is the brand block:

        ```
        organization: Riverbend Credit Union
        **button_color:** `#f47b20`
        panel_start: #3B1D60 (from the header)
        panel_end: #6B3FA0
        page_color: #FBF7FF
        text_color: #222
        headline: Welcome back, neighbor
        message: Sign in to {organization} to see your accounts.
        hint: Email address
        help: Use the email address on your membership.
        corners: Soft
        help_page: [Help](https://help.example/sign-in)
        privacy_page: http://privacy.example
        terms_page:
        notes: Colors came from the website header: please check the orange.
        ```
        Let me know if you want changes.
        """;

    static BrandLogo TestLogo(bool light)
    {
        var visual=new System.Windows.Media.DrawingVisual();
        using(var dc=visual.RenderOpen())dc.DrawEllipse(light?System.Windows.Media.Brushes.White:System.Windows.Media.Brushes.Indigo,null,new(300,100),290,90);
        var image=new System.Windows.Media.Imaging.RenderTargetBitmap(600,200,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(visual);
        return BrandLogo.Inspect(image);
    }

    static async Task CheckThemeLinks(Action<bool,string> check,ModernChecks h,Graph g,Func<Func<Task>,Task<string>> fails)
    {
        h.noThemes=false;h.pair=true;h.writes.Clear();
        string app=h.client.ToString();
        ThemeLink day=new(h.theme.ToString(),"Day"),night=new(h.tenant.ToString(),"Night");
        ThemeMove Move(ThemeLink? from,ThemeLink? to)=>new(h.tenant,h.client,"Portal",from,to,"Company branding");
        string Uses()=>string.Join(" ",h.looks.Select(l=>$"{(l.theme==day.Id?"Day":"Night")}:{string.Join(",",l.apps.Select(a=>a==app?"Portal":"Other"))}"));
        await g.MoveTheme(Move(null,day),default);
        var first=JsonNode.Parse(h.bodies.Single())!;
        check(Uses()=="Day:Portal" && h.writes.Single()=="POST /beta/identity/authenticationEventListeners" && first["@odata.type"]!.ToString()=="#microsoft.graph.onPageRenderStartListener" && (int)first["priority"]! ==500 &&
            !(bool)first["conditions"]!["applications"]!["includeAllApplications"]! && first["handler"]!["@odata.type"]!.ToString().EndsWith("onPageRenderStartBrandingOverrideHandler"),"A theme's first app creates its record, and only for that app");
        h.looks.Add(("night",night.Id,["99999999-9999-9999-9999-999999999999"]));
        h.writes.Clear();
        h.rejectTheme=night.Id;h.rejectLooks=2;
        await g.MoveTheme(Move(day,night),default);
        check(Uses()=="Day: Night:Other,Portal" && h.writes[0].StartsWith("DELETE") && h.writes.Count==4 && h.writes[^1].EndsWith("/night/conditions/applications/includeApplications"),"Changing a theme takes the old one off first, waits for the new one and leaves other apps alone");
        h.writes.Clear();
        check((await fails(()=>g.MoveTheme(Move(day,null),default))).Contains("changed") && (await fails(()=>g.MoveTheme(Move(night,day with{Name="Old"}),default))).Contains("renamed") && h.writes.Count==0,"A theme changed or renamed by someone else stops the move");
        h.rejectTheme=day.Id;h.rejectLooks=99;
        check((await fails(()=>g.MoveTheme(Move(night,day),default))).Contains("Night was restored") && Uses()=="Day: Night:Other,Portal","A failed change puts the old theme back");
        h.rejectCode=403;h.writes.Clear();
        check((await fails(()=>g.MoveTheme(Move(night,day),default))).Contains("HTTP 403") && Uses()=="Day: Night:Other,Portal" && h.writes.Count==3,"A refused change is not repeated, and the old theme comes back");
        h.rejectCode=400;h.rejectLooks=0;h.loseAnswer=true;h.writes.Clear();
        await g.MoveTheme(Move(night,day),default);
        check(Uses()=="Day:Portal Night:Other" && h.writes.Count==2,"A change that landed without an answer is not sent twice");
        await g.MoveTheme(Move(day,null),default);
        check(Uses()=="Day: Night:Other","Removing a theme leaves the theme and other apps as they are");
        check((await fails(()=>g.MoveTheme(Move(null,day) with{Tenant=Guid.NewGuid()},default))).Contains("Tenant"),"Theme change is bound to the reviewed tenant");
        h.noThemes=true;h.pair=false;h.writes.Clear();
    }

    static async Task CheckBrand(Action<bool,string> check,Func<byte[],System.Windows.Media.Imaging.BitmapFrame> image)
    {
        var prompt=new BrandRequest("Riverbend","riverbend.example","","Formal").Prompt();
        check(prompt.Contains("for Riverbend.") && prompt.Contains("Website: riverbend.example") && !prompt.Contains("Who signs in and why") && !prompt.Contains("\n\n\n") && prompt.Contains("Do not write HTML"),
            "Prompt includes only the details entered and asks for a short reply");
        check(BrandReply.Read(prompt,"").Error.Contains("prompt") && BrandReply.Read("I cannot help","").Error.StartsWith("No colors") && BrandReply.Read("","").Error=="",
            "Pasting the prompt or an unrelated reply is explained");
        var reply=BrandReply.Read(Reply,"Typed");
        check(reply.Kit is {Button:"#F47B20",PanelStart:"#3B1D60",Text:"#222222",Corners:"soft",Headline:"Welcome back, neighbor"} && reply.Details.Organization=="Riverbend Credit Union" &&
            reply.Details.Help=="https://help.example/sign-in" && reply.Notes.StartsWith("Colors came"),"Reply is read through chat text, markdown and short hex codes");
        check(reply.Changes.Any(c=>c.StartsWith("Darkened the button color from #F47B20")) && reply.Changes.Any(c=>c.Contains("privacy_page")) && reply.Details.Privacy=="","Unreadable colors and unsafe links are corrected and reported");
        var hostile=BrandReply.Read(Reply.Replace("Welcome back, neighbor","<img src=x>").Replace("Use the email address on your membership.","Call us at https://evil.example"),"");
        check(hostile.Kit!.Headline==BrandKit.Harbor.Headline && hostile.Kit.Help==BrandKit.Harbor.Help && hostile.Changes.Count(c=>c.StartsWith("Used the standard"))==2,"Markup and links in wording are replaced");
        check(BrandReply.Read(Reply.Replace("page_color: #FBF7FF","page_color: light purple"),"").Error.Contains("page_color"),"A missing color is named");
        var again=BrandReply.Read(reply.Kit!.Write(reply.Details),"");
        check(again.Kit==reply.Kit && again.Details==reply.Details && again.Notes=="","Brand file saves and loads without changes");
        check(BrandReply.Read(BrandKit.Harbor.Write(new("Contoso")).Replace("\n","\r\n"),"") is {Error:"",Changes.Length:0} harbor && harbor.Kit==BrandKit.Harbor with{Name="Your brand"},"Harbor is a valid brand file");
        var theme=new ModernTheme(reply.Kit!,new(TestLogo(false)));
        var page=theme.Page(reply.Details);
        check(page.Contains("Sign in to Riverbend Credit Union to see") && page.Contains("--link: "+theme.LightRamp[6]) && !page.Contains("{{") && !page.Contains("#136C68") && page.Contains("src=\"data:image/png;base64,") &&
            page.Contains("alt=\"Riverbend Credit Union\"") && !page.Contains("<script"),"Custom page takes the brand's colors, words and logo");
        var tokens=JsonNode.Parse(theme.Tokens())!["lightTheme"]!;
        check(tokens["themeColorRamp"]!["80"]!.ToString()==theme.LightRamp[7] && tokens["primaryButtonStyles"]!["borderRadius"]!.ToString()=="4px","Styling file takes the brand's colors and corners");
        foreach(bool light in new[]{false,true})
        {
            var logo=TestLogo(light);
            var branded=new ModernTheme(reply.Kit!,new(logo));
            var banner=image(branded.Banner(false,1));
            check(logo.Transparent && logo.Light==light && banner.PixelHeight==36 && banner.PixelWidth<=245 && branded.Square().Length<=10*1024 && branded.Background(false).Length<300*1024,
                "Uploaded logo fits the Entra limits, light "+light);
        }
        foreach(var style in SignInStyle.All)
        {
            var look=new ModernTheme(BrandKit.For(style.Key));
            var light=look.Background(false);var dark=look.Background(true);
            check(look.Adjusted.Length==0 && light.Length<300*1024 && dark.Length<300*1024 && light.SequenceEqual(dark)==style.Night && Math.Abs(look.Thumbnail(false,360).PixelWidth/(double)look.Thumbnail(false,360).PixelHeight-16/9d)<.01,
                $"{style.Name} is ready to use as designed, light {light.Length/1024} KB, dark {dark.Length/1024} KB");
            bool stored=style.Key is "architecture" or "botanical" or "midcentury" or "hills";
            foreach(var data in new[]{light,dark})
            {
                var frame=System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(data),System.Windows.Media.Imaging.BitmapCreateOptions.None,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                check(frame.PixelWidth==1920 && frame.PixelHeight==1080 && data[0]==0xFF && data[1]==0xD8,style.Name+" background is a 1920 x 1080 JPEG");
            }
            var recolored=new ModernTheme(look.Kit with{PanelStart="#5A1F4F",PanelEnd="#B0306A"}).Background(false);
            check(StyleArt.Photo(style.Key,false)!=null==stored && StyleArt.Photo(style.Key,true)!=null==stored && recolored.SequenceEqual(light)==stored,
                style.Name+(stored?" uses its stored image pair":" background follows the brand colors"));
            var html=look.Page(new("Contoso","https://help.example"));
            check(html.Split("id=\"sisuBox\"").Length==2 && html.Contains("<div id=\"sisuBox\"></div>") && !html.Contains("{{") && !html.Contains("<script") && !System.Text.RegularExpressions.Regex.IsMatch(html,"(src=\"(?!data:)|url\\(\"?(?!data:|\"data:)|@import)") && System.Text.Encoding.UTF8.GetByteCount(html)<=25*1024 && System.Text.Encoding.UTF8.GetByteCount(look.Tokens())<=25*1024,
                style.Name+$" page is complete, loads nothing from other sites and fits Entra's 25 KB limit ({html.Length/1024d:0.0} KB)");
            var file=BrandReply.Read(look.Kit.Write(new("Contoso")),"");
            check(file.Kit==look.Kit with{Name="Your brand"} && file.Changes.Length==0,style.Name+" is a valid brand file");
        }
        check(BrandReply.Read(Reply,"","hills").Kit!.Style=="hills" && BrandReply.Read("style: Aurora\n"+Reply,"","hills").Kit!.Style=="aurora" && BrandReply.Read("style: evil\n"+Reply,"","hills").Kit!.Style=="hills","Replies keep the chosen style and brand files can name their own");
        var night=JsonNode.Parse(new ModernTheme(BrandKit.For("aurora")).Tokens())!;
        check(JsonNode.DeepEquals(night["lightTheme"],night["darkTheme"]) && new ModernTheme(BrandKit.For("aurora")).Page(new("Contoso")).Contains("content=\"dark\""),"Modern dark stays dark on every device");
        var pair=new ModernTheme(BrandKit.For("minimal"),new(TestLogo(false),TestLogo(true)));
        check(!pair.Banner(false,1).SequenceEqual(pair.Banner(true,1)) && pair.Page(reply.Details).Contains("class=\"logo day\"") && pair.Page(reply.Details).Contains("class=\"logo night\""),"A second logo is used in dark mode");
        CheckFullest();
        void CheckFullest()
        {
            var noisy=new byte[900*200*4];new Random(5).NextBytes(noisy);
            var busy=BrandLogo.Inspect(System.Windows.Media.Imaging.BitmapSource.Create(900,200,96,96,System.Windows.Media.PixelFormats.Bgr32,null,noisy,900*4));
            var full=new ModernTheme(BrandKit.For("midcentury"),new(busy,busy)).Page(new(new string('N',60),"https://help.example/"+new string('h',150),"https://privacy.example/"+new string('p',150),"https://terms.example/"+new string('t',150)));
            check(System.Text.Encoding.UTF8.GetByteCount(full)<=25*1024 && !full.Contains("{{"),"The fullest page still fits the limit");
        }
        await Task.CompletedTask;
    }

    sealed class DomainFake(Func<HttpResponseMessage> answer):HttpMessageHandler
    {
        internal string Asked="";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Asked=request.RequestUri!.ToString();return Task.FromResult(answer());}
    }

    static async Task CheckDomain(Action<bool,string> check)
    {
        var id=Guid.NewGuid().ToString();
        var plan=DomainPlan.From(" https://Login.Contoso.com/ ","contoso.onmicrosoft.com",id.ToUpperInvariant());
        check(plan.Issue()=="" && plan.Host=="login.contoso.com" && plan.Subdomain=="contoso" && plan.TenantId==id,"Domain guide cleans pasted addresses");
        foreach(var bad in new[]{"","contoso.com","login.contoso.com/path","login contoso.com","login.contoso.com;calc","x.ciamlogin.com","-a.contoso.com","login.contoso.com && dir","login_x.contoso.com"})
            check(DomainPlan.From(bad,"contoso",id).Issue()!="","Domain guide refuses "+bad);
        check(DomainPlan.From("login.contoso.com","a b",id).Issue()!="" && DomainPlan.From("login.contoso.com","contoso","x").Issue()!="","Domain guide needs a valid tenant");
        check(plan.Commands[2].Value.Contains(" what-if ") && plan.Commands[3].Value.Contains(" create ") && plan.Commands.Skip(2).All(c=>c.Value.Contains("customDomain=login.contoso.com tenantSubdomain=contoso")) &&
            plan.Records[0].Value=="_dnsauth.login.contoso.com" && plan.Configuration==$"https://login.contoso.com/{id}/v2.0/.well-known/openid-configuration","Domain guide fills commands, records and addresses");
        var bicep=DomainPlan.Template();
        check(plan.Commands[2].Value.Split(' ').Where(p=>p.Contains('=')).All(p=>bicep.Contains("param "+p.Split('=')[0]+" string")) && plan.Records.Where(r=>r.Value.Contains('_') && r.Value.Contains(" from ")).All(r=>bicep.Contains("output "+r.Value.Split(' ')[0])) &&
            !bicep.Contains("healthProbe") && !bicep.Contains("cacheConfiguration"),"Commands and records match the saved Bicep file");
        async Task<(bool Ready,string Message)> Ask(int code,string body)
        {
            using var handler=new DomainFake(()=>new((HttpStatusCode)code){Content=new StringContent(body)});
            using var http=new HttpClient(handler);
            var result=await plan.Check(http,default);
            check(handler.Asked==plan.Configuration,"Domain check reads only the public address");
            return result;
        }
        async Task<string> Broken(HttpRequestError error)
        {
            using var handler=new DomainFake(()=>throw new HttpRequestException(error));
            using var http=new HttpClient(handler);
            return (await plan.Check(http,default)).Message;
        }
        check((await Ask(200,$$"""{"issuer":"https://{{id}}.ciamlogin.com/{{id}}/v2.0"}""")).Ready && !(await Ask(200,"<html>Parked</html>")).Ready && !(await Ask(200,"""{"issuer":"https://other"}""")).Ready,"Only your tenant's answer counts as working");
        check((await Ask(400,"AADSTS399265: x")).Message.Contains("not verified") && (await Ask(400,"AADSTS399280: x")).Message.Contains("custom URL domain") && (await Ask(404,"")).Message.Contains("404"),"Domain check names the unfinished Entra step");
        check((await Broken(HttpRequestError.NameResolutionError)).StartsWith("DNS") && (await Broken(HttpRequestError.SecureConnectionError)).Contains("certificate") && (await Broken(HttpRequestError.ConnectionError)).StartsWith("Could not reach"),"Domain check separates DNS, certificate and connection problems");
    }
}
