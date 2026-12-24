using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// The risks before a conversion, and the second half of one: giving people their groups, or going back.
public partial class MainWindow
{
    bool ToPassword=>SignInPreset?.Migration==Goal.ToPassword;

    // What happens to each part of an account, with a tag that can be read at a glance.
    static void Fates(Panel body,params (string What,string Detail,string Tag,Tone Tone)[] rows)
    {
        var list=new StackPanel();
        for(int i=0;i<rows.Length;i++)
        {
            var (what,detail,tag,tone)=rows[i];
            var chip=Chips.Make(tag,tone);
            chip.Margin=new Thickness(16,0,0,0);
            DockPanel.SetDock(chip,Dock.Right);
            var text=new StackPanel();
            text.Children.Add(new TextBlock{Text=what,FontWeight=FontWeights.SemiBold,Foreground=Ink});
            text.Children.Add(new TextBlock{Text=detail,FontSize=13,Foreground=Muted,Margin=new Thickness(0,1,0,0)});
            var row=new DockPanel();
            row.Children.Add(chip);
            row.Children.Add(text);
            System.Windows.Automation.AutomationProperties.SetName(row,$"{what}: {tag}. {detail}");
            list.Children.Add(new Border{BorderBrush=Frozen("#E6EEF3"),BorderThickness=new Thickness(0,0,0,i==rows.Length-1?0:1),Padding=new Thickness(14,8,14,9),Child=row});
        }
        body.Children.Add(new Border{BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Child=list});
    }

    void DrawConsequences(StackPanel body)
    {
        if(ToPassword)
        {
            Fates(body,
                ("Object ID","Apps that store data under the old ID will see a new person.","New ID",Tone.Bad),
                ("Email address, profile and custom attributes","Moved or copied to the new account.","Copied",Tone.Good),
                ("Groups","You add them in a second step, once the person has set up MFA.","Later",Tone.Warn),
                ("Authenticator app and phone","The person sets them up again.","Not copied",Tone.Warn),
                ("Apps assigned directly, and consents","The script lists the apps. You assign them by hand.","Not copied",Tone.Warn),
                ("Original account","Disabled and renamed, never deleted. You can bring it back.","Kept",Tone.Good));
            Words(body,"Someone who already has a username or password sign-in keeps the account and its ID.",top:10);
            Heading(body,"Confirm before you continue",12);
            Option(body,"\uE8D7","Our apps can handle a new ID","I checked every app that uses this tenant, or we accept that old data stays behind.",convert.AppsReady,on=>convert.AppsReady=on);
            Option(body,"\uE72E","Password reset works in this user flow","A test customer chose Forgot password? and set a new password. Without it, nobody can sign in again.",convert.ResetReady,on=>convert.ResetReady=on);
            return;
        }
        Fates(body,
            ("Object ID","The account stays the same, so apps still recognize the person.","Stays",Tone.Good),
            ("Password","Replaced by a code that is sent to their inbox each time.","Removed",Tone.Warn),
            ("Passkeys","Microsoft doesn’t offer them yet to customers who sign in with a code.","Not available",Tone.Bad),
            ("Second factor","An email code can’t count twice, so MFA needs SMS or an authenticator app.","Check",Tone.Warn),
            ("Going back to a password","Most people then need a new account with a new ID.","Hard",Tone.Bad));
        Heading(body,"Confirm before you continue",16);
        Option(body,"\uE7BA","This isn’t easy to reverse","I know that going back to a password later means new accounts for most people.",convert.OneWay,on=>convert.OneWay=on);
    }

    string? ConsequencesNeed()=>ToPassword?convert.AppsReady && convert.ResetReady?null:"Confirm both points to continue":convert.OneWay?null:"Confirm this to continue";

    // ---- Finish or undo ----

    void DrawJournal(StackPanel body)
    {
        if(convert.Journal is not {} journal)
        {
            Tip(body,"The journal is the .jsonl file you named before the conversion started. A copy of the customer list is saved beside it, with the same name.");
            Action(Actions(body,14),"Choose the journal…",PickJournal,false);
        }
        else
        {
            body.Children.Add(FileSummary(Path.GetFileName(journal.File),journal.People.Length==1?"1 person":$"{journal.People.Length:N0} people","\uE9F9"));
            var states=new WrapPanel{Margin=new Thickness(0,12,0,0)};
            foreach(var group in journal.People.GroupBy(p=>Progress(p.State)))
            {
                var chip=Chips.Make($"{group.Count():N0}  {group.Key.Text}",group.Key.Tone);
                chip.Margin=new Thickness(0,0,8,8);
                states.Children.Add(chip);
            }
            body.Children.Add(states);
            Heading(body,"Customer list",10);
            if(convert.List is {} list)Row(body,Path.GetFileName(list.Path),"The same file that was used for the conversion.",new TextBlock{Text="Matches the journal",Foreground=Muted},true);
            else
            {
                Words(body,"The list isn’t beside the journal. Choose the CSV that was used for this conversion. It must be unchanged.");
                Action(Actions(body,0),"Choose the CSV…",PickJournalList,false);
            }
            Action(Actions(body,10),"Choose another journal…",PickJournal);
        }
        if(convert.Note!="")Tip(body,convert.Note,true);
    }

    static (string Text,Tone Tone) Progress(string state)=>state switch
    {
        "converted"=>("Converted, not finished",Tone.Warn),"finished"=>("Finished",Tone.Good),"undone"=>("Undone",Tone.Plain),
        "started" or "attention"=>("Interrupted, undo now",Tone.Bad),_=>("Not converted",Tone.Plain)
    };

    string? JournalNeed()=>graph==null?"Connect a tenant to continue":convert.Journal==null?"Choose the journal":
        convert.Journal.Tenant!=graph.Tenant.Id?"This journal is from another tenant. Connect to that one":convert.List==null?"Choose the CSV":null;

    void PickJournal()
    {
        var dialog=new OpenFileDialog{Filter="Conversion journal|*.jsonl"};
        if(dialog.ShowDialog(this)==true)UseJournal(dialog.FileName);
    }

    internal void UseJournal(string path)
    {
        convert.Journal=null;convert.List=null;convert.Undo=null;convert.Who.Clear();convert.Note="";
        try
        {
            convert.Journal=ConversionJournal.Read(path);
            var beside=Path.ChangeExtension(path,".csv");
            if(File.Exists(beside))UseJournalList(beside);
        }
        catch(InvalidDataException error){convert.Note=error.Message;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){convert.Note="This file can’t be opened. Close it in other programs, then choose it again.";}
        DrawScreen();
    }

    void PickJournalList()
    {
        var dialog=new OpenFileDialog{Filter="CSV|*.csv"};
        if(dialog.ShowDialog(this)!=true)return;
        UseJournalList(dialog.FileName);
        DrawScreen();
    }

    void UseJournalList(string path)
    {
        convert.Note="";
        try
        {
            var list=Import.Read(path);
            if(list.Digest!=convert.Journal!.Digest)convert.Note=$"{Path.GetFileName(path)} isn’t the list from this conversion, or it changed since.";
            else if(convert.Journal.EmailColumn<0 || convert.Journal.EmailColumn>=list.Headers.Length || convert.Journal.People.Any(p=>p.Record<1 || p.Record>list.Records.Count))
                convert.Note="The journal is damaged and doesn’t match its list. Check both accounts of each person in Entra.";
            else convert.List=(path,list);
        }
        catch(Exception error){convert.Note=Import.Explain(error);}
    }

    void DrawFollowUp(StackPanel body)
    {
        var people=convert.Journal!.People;
        int finish=people.Count(p=>p.CanFinish),undo=people.Count(p=>p.CanUndo);
        Choice(body,"\uE902","Finish","Give people their groups. The script leaves out anyone who hasn’t set up MFA yet, so you can run it again later.",convert.Undo==false,
            ()=>convert.Undo=false,finish==0?"Nobody is waiting for this":"Check first that it’s really them. Anyone who can read their email could have set the password",finish>0,finish>0);
        Choice(body,"\uE7A7","Undo","Bring the original accounts back, with email codes and their groups. The new accounts are disabled.",convert.Undo==true,
            ()=>{convert.Undo=true;if(undo==1)convert.Who.Add(people.Single(p=>p.CanUndo).Record);},undo==0?"Nobody can be undone":"Anything your apps saved under the new ID stays there",undo>0,undo>0);
        if(convert.Undo!=true || undo<2)return;
        Heading(body,"Who should go back?",10);
        foreach(var person in people.Where(p=>p.CanUndo))
        {
            var (text,tone)=Progress(person.State);
            var line=new WrapPanel();
            line.Children.Add(new TextBlock{Text=convert.List!.Value.File.Records[person.Record-1][convert.Journal.EmailColumn],VerticalAlignment=VerticalAlignment.Center});
            var chip=Chips.Make(text,tone);
            chip.Margin=new Thickness(12,0,0,0);
            line.Children.Add(chip);
            var box=new CheckBox{Content=line,IsChecked=convert.Who.Contains(person.Record),Margin=new Thickness(2,0,0,8)};
            System.Windows.Automation.AutomationProperties.SetName(box,((TextBlock)line.Children[0]).Text);
            box.Click+=(_,_)=>{if(box.IsChecked==true)convert.Who.Add(person.Record);else convert.Who.Remove(person.Record);CheckScreen();};
            body.Children.Add(box);
        }
    }

    // Everything the script needs to pick up where the journal ends.
    internal (string Script,Dictionary<string,string?> Parameters,string[] People) FollowUp()
    {
        var journal=convert.Journal!;
        var (path,list)=convert.List!.Value;
        bool undo=convert.Undo==true;
        Dictionary<string,string?> parameters=new(){["Csv"]=path,["Apply"]=null,["Journal"]=journal.File};
        if(undo){parameters["Undo"]=null;parameters["Only"]=string.Join(',',convert.Who.Order());}
        else parameters["Finish"]=null;
        var people=journal.People.Where(p=>undo?convert.Who.Contains(p.Record):p.CanFinish).Select(p=>list.Records[p.Record-1][journal.EmailColumn]).ToArray();
        return (ScriptExport.Build(Goal.ToPassword,journal.Tenant,list,[journal.EmailColumn,-1,-1,-1],journal.Flow),parameters,people);
    }

    async Task<bool> RunFollowUp()
    {
        if(graph is not {} directory)return false;
        var (script,parameters,people)=FollowUp();
        if(Overlaps(directory,people))return false;
        string file=convert.Journal!.File;
        bool undo=convert.Undo==true;
        if(await RunInTab(directory,$"{(undo?"Undo":"Finish")} {HowMany(people.Length)}",script,parameters,people)==null)return false;
        // The person may have left this step while PowerShell was open.
        if(convert.Journal?.File!=file)return false;
        UseJournal(file);
        if(convert.Journal!=null)Status.Text=undo?"The journal shows who is back on their original account.":"The journal shows who is finished. Run it again for people who set up MFA later.";
        return false;
    }

    // Finish and undo need this exact list later, even if the original file is edited or moved.
    internal string KeepList(string journal)
    {
        if(file?.Bytes!=null || Mode!=Goal.ToPassword)return SaveList(journal);
        var path=Path.ChangeExtension(journal,".csv");
        if(!File.Exists(path))File.Copy(importPath!,path);
        return Import.Read(path).Digest==file!.Digest?path:throw new InvalidDataException($"{Path.GetFileName(path)} already exists or your CSV changed. Check the file again, then choose another name.");
    }
}
