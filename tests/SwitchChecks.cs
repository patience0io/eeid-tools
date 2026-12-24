using System.IO;
using System.Net.Http;
using Eeid;

// Turning sign-in on or off: who may be changed, what is sent and what a file may look like.
internal static class SwitchChecks
{
    static SwitchRow Row(string key)=>new(1,key);

    internal static void CheckFiles(Action<bool,string> check)
    {
        static Import File(string[] headers,params string[][] rows)=>new(headers,[..rows],"");
        check(SignInSwitch.Column(File(["Name","Email","Object ID"]))==2 && SignInSwitch.Column(File(["Sign-in email","City"]))==0 && SignInSwitch.Column(File(["Who"]))==-1,"The best column is chosen and an unknown one is not guessed");
        var rows=SignInSwitch.Rows(File(["Email"],["ana@example.org"],[" ANA@example.org "],[""]),0);
        check(rows[0].State==SwitchState.Unchecked && rows[1] is {State:SwitchState.Skipped,Note:"Listed twice"} && rows[2] is {State:SwitchState.Skipped,Key:"Row 4"},"Repeats and empty cells are left out");
        SwitchRow[] twice=[Row("ana_1") with{Id=PeopleChecks.Ana,State=SwitchState.Ready},Row("ana@example.org") with{Id=PeopleChecks.Ana,State=SwitchState.Ready}];
        SignInSwitch.RejectRepeats(twice);
        check(twice[0].State==SwitchState.Ready && twice[1].State==SwitchState.Skipped,"Two addresses of one person change once");
        var path=Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllText(path,SignInSwitch.Report([twice[0] with{Name="=cmd()",Note="Turned off"}]),Import.Spreadsheet);
            var back=Import.Read(path);
            check(SignInSwitch.Column(back)==0 && back.Records[0][0]==PeopleChecks.Ana.ToString() && back.Records[0][1]=="'=cmd()","Saved results can be used as the next list and can’t run in a spreadsheet");
        }
        finally{System.IO.File.Delete(path);}
        foreach(var ids in new Guid[][]{[],[Guid.Empty],[PeopleChecks.Ana,PeopleChecks.Ana]})
            try{SignInSwitch.Script(Guid.NewGuid(),Guid.NewGuid(),true,ids);check(false,"A bad list makes no script");}catch(InvalidDataException){}
    }

    internal static async Task Run(Action<bool,string> check)
    {
        var (graph,live)=await PeopleChecks.Connect();
        async Task<SwitchRow> Go(string key,bool on,bool apply)=>(await graph.Switch(Row(key),on,apply,default)).Item1;
        var ana=await Go("ana@example.org",false,false);
        check(ana is {State:SwitchState.Ready,On:true,Name:"Ana Silva",Note:"Will be turned off"} && ana.Id==PeopleChecks.Ana && live.Writes.Count==0,"A check finds the person and changes nothing");
        check((await Go("ana_1",false,false)).Id==PeopleChecks.Ana && (await Go(PeopleChecks.Ana.ToString(),true,false)).State==SwitchState.Same,"A username or object ID works too");
        check((await Go("nobody@example.org",false,false)).State==SwitchState.Skipped && (await Go(Guid.NewGuid().ToString(),false,false)).Note=="Nobody was found","Unknown people are left out");
        check(await Go(PeopleChecks.Root.ToString(),false,true) is {State:SwitchState.Skipped} && live.Writes.Count==0,"An administrator is never changed");
        live[PeopleChecks.Ana,"userType"]="Guest";
        check((await Go("ana_1",false,true)).Note.StartsWith("Not a customer") && live.Writes.Count==0,"A guest is never changed");
        live[PeopleChecks.Ana,"userType"]="Member";
        live[PeopleChecks.Ana,"onPremisesSyncEnabled"]=true;
        check((await Go("ana_1",false,true)).Note.StartsWith("Synced") && live.Writes.Count==0,"A synced account is never changed");
        live[PeopleChecks.Ana,"onPremisesSyncEnabled"]=null;
        live.RoleGroups.Add(PeopleChecks.Portal);
        check((await graph.Switch(ana,false,true,default)).Item1 is {State:SwitchState.Skipped} late && late.Note.Contains("administrator") && live.Writes.Count==0,"A role gained after the check stops the change");
        live.RoleGroups.Clear();
        var off=(await graph.Switch(ana,false,true,default)).Item1;
        check(off is {State:SwitchState.Done,On:false,Note:"Turned off"} && live.Writes.Count==1 && live.LastPatch.EnumerateObject().Single() is {Name:"accountEnabled"},"Only the sign-in setting is sent");
        check((await graph.Switch(ana,false,true,default)).Item1.State==SwitchState.Same && live.Writes.Count==1,"Running it again sends nothing");
        live.Refuse=403;
        check(await Go("ana_1",true,true) is {State:SwitchState.Failed,Note:"Your role can’t change this person"},"A refusal explains the role");
        live.Refuse=0;
        live.LoseAnswers=true;
        check(await Go("ana_1",true,true) is {State:SwitchState.Unsure},"A lost answer is never called a success or a failure");
        live.LoseAnswers=false;
        using var stopped=new CancellationTokenSource();
        stopped.Cancel();
        int before=live.Writes.Count;
        check((await graph.Switch(Row("ana_1"),false,true,stopped.Token)).Item1.State==SwitchState.Failed && live.Writes.Count==before,"Stop sends nothing new");
        // Same rules in the exported script.
        check(SignInSwitch.Script(Guid.NewGuid(),Guid.NewGuid(),false,[PeopleChecks.Ana]).Contains($"'{PeopleChecks.Ana}'"),"The script holds the chosen people");
    }
}
