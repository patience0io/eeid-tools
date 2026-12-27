using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Eeid;

// Which way of adding customers fits, which user flow they can use, and what to tell them afterwards.
public partial class MainWindow
{
    const string InviteHelp="https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-invite-external-identity-provider-users-customers",
        AdminHelp="https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-manage-admin-accounts";

    void DrawWaysIn(StackPanel body)=>Fold(body,"create.ways","Create, invite or let them register?","",inside=>{
        void Way(string who,string how,string chip,Tone tone=Tone.Plain)=>Line(inside,who,how,Chips.Make(chip,tone));
        Way("Anyone may join, such as a public shop","Use a user flow with sign-up on. You don’t need to create accounts first.","Let them register");
        Way("Only customers you know, such as a vendor portal","Create their accounts here, and use a user flow with sign-in only. Nobody else can register.","Create",Tone.Good);
        Way("Business customers who use their employer’s Entra account","Create them here as work accounts. You need each person’s object ID. Try one person first.","Create",Tone.Good);
        Way("The same, but you don’t know their IDs","An invitation fits best, but Microsoft’s own pages disagree about using it for customers. Test it in Entra first.","Invite");
        Way("Someone who will help manage this tenant","Invite them in Entra as an administrator. They aren’t a customer.","Invite");
        Rich(inside,$"Microsoft’s pages: [invite customers]({InviteHelp})   ·   [invite administrators]({AdminHelp})",true,2).FontSize=13;
    });

    // Creating an account doesn't choose where it can be used. The user flow has to offer the same method.
    void DrawFlowsFor(StackPanel body)
    {
        if(inventory==null || inventory.Issues.ContainsKey(Graph.Flows))return;
        string[] wanted=[..create.Password?[FlowSpec.Password]:Array.Empty<string>(),..create.Otp?[FlowSpec.Otp]:Array.Empty<string>()];
        if(wanted.Length==0)return;
        var flows=inventory.In(Graph.Flows).Where(f=>f.ProviderKeys.Intersect(wanted).Any()).OrderBy(f=>f.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        static bool Closed(InventoryItem flow)=>flow.Fields.GetValueOrDefault("Sign-up allowed")?.ToLowerInvariant()=="false";
        Heading(body,"Which user flow will they use?");
        if(flows.Length==0){Tip(body,"No user flow offers this yet, so these customers couldn’t sign in. Create a user flow under Sign-in first.",true);return;}
        foreach(var flow in flows.OrderBy(f=>!Closed(f)).Take(5))
        {
            string apps=string.Join(", ",flow.Related.Where(a=>a.Area==Graph.Apps).Select(a=>a.Name).Take(3));
            Line(body,flow.Name,FlowMethods(flow)+(apps==""?"   ·   No app uses it yet":"   ·   "+apps),Closed(flow)?Chips.Make("Sign-in only",Tone.Good):Chips.Make("Anyone can register"));
        }
        if(flows.Length>5)Words(body,$"and {flows.Length-5} more").FontSize=13;
        // Each method needs a flow of its own kind.
        var missing=wanted.Where(w=>!flows.Any(f=>f.ProviderKeys.Contains(w))).Select(w=>w==FlowSpec.Password?"email and password":"an email code").ToArray();
        if(missing.Length>0)Tip(body,$"No user flow offers {string.Join(" or ",missing)} yet, so those customers couldn’t sign in.",true);
        else if(!flows.Any(Closed))Tip(body,"Anyone can register in "+(flows.Length==1?"this user flow":"these user flows")+". If only the customers you create should get in, link your app to a user flow with sign-in only.",true);
        Words(body,"If your app only lets in assigned people, also add these customers to one of its groups.",top:8).FontSize=13;
    }

    // ---- Telling them ----

    static EmailReader Reader(Person person)=>new(person.Email,person.DisplayName,person.AccountType);

    // The email starts from here, so the names, addresses and kinds of account are already known.
    void DrawEmailOffer(StackPanel body,EmailReader[] people)
    {
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        text.Children.Add(new TextBlock{Text=people.Length==1?"Send a welcome email":$"Send {people.Length:N0} welcome emails",FontSize=16,FontWeight=FontWeights.SemiBold});
        text.Children.Add(new TextBlock{Text="Choose a template and make it yours. Then copy it, open it in your mail app, or send it from your mailbox.",Foreground=Muted,LineHeight=20,Margin=new Thickness(0,3,16,0)});
        var row=new DockPanel();
        var write=new Button{Style=(Style)FindResource(typeof(Button)),Content="Write the email   →"};
        write.Click+=(_,_)=>OpenEmails(people,guide);
        DockPanel.SetDock(write,Dock.Right);
        row.Children.Add(write);
        row.Children.Add(IconTile("\uE715"));
        row.Children.Add(text);
        body.Children.Add(new Border{Background=Frozen("#F4F9FA"),BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(16,14,16,14),Child=row});
    }

    Result[] Made=>Assess?[]:rows.Where(r=>r.Status=="Created").ToArray();

    void DrawTellCustomers(StackPanel body)
    {
        create.Told=true;
        DrawEmailOffer(body,[..Made.Select(r=>Reader(r.Person))]);
        Heading(body,"What it says");
        foreach(var kind in Made.GroupBy(r=>r.Person.AccountType,StringComparer.OrdinalIgnoreCase).OrderByDescending(g=>g.Count()))
            Line(body,KindName(kind.Key),kind.Key.ToLowerInvariant() switch{"emailotp"=>"They enter their email address and get a new code each time.","federated"=>"They sign in with the account they already use at work.",
                _=>"They choose Forgot password, type a code from their inbox and set a password."},Chips.Make(kind.Count()==1?"1 customer":$"{kind.Count():N0} customers"));
        Words(body,"If your app only lets in assigned people, add these customers to one of its groups first.",top:10).FontSize=13;
    }
}
