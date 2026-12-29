using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Net.Mime;
using System.Net.Sockets;
using System.Security;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using Microsoft.Identity.Client;

namespace Eeid;

// Why an email didn't leave. Unsure means it may have been sent anyway. Stop means the next one would fail too.
internal sealed class MailError(string message,bool unsure=false,bool stop=false):Exception(message)
{
    internal bool Unsure=>unsure;
    internal bool Stop=>stop;
}

internal interface IMailer:IDisposable
{
    // The address that customers see.
    string Sender {get;}
    Task Send(string to,string name,CustomerEmail email,CancellationToken ct);
}

// Sends from a Microsoft 365 mailbox, as the person who signs in. The sign-in stays in memory and ends with the app.
internal sealed class GraphMailer(HttpClient http,Func<CancellationToken,Task<string>> token,string account,string sendAs):IMailer
{
    internal static readonly string[] Scopes=["Mail.Send"],AsAnother=["Mail.Send","Mail.Send.Shared"];
    static readonly HttpClient Client=new(new Log.Wire(new HttpClientHandler{AllowAutoRedirect=false})){Timeout=TimeSpan.FromSeconds(60)};
    internal string Account=>account;
    public string Sender=>sendAs==""?account:sendAs;
    public void Dispose(){}

    internal static async Task<GraphMailer> Connect(string tenant,Guid client,string sendAs,CancellationToken ct,string account="")
    {
        var app=PublicClientApplicationBuilder.Create(client.ToString()).WithAuthority($"https://login.microsoftonline.com/{tenant}").WithRedirectUri("http://localhost").Build();
        var scopes=(sendAs==""?Scopes:AsAnother).Select(s=>"https://graph.microsoft.com/"+s).ToArray();
        var login=await Graph.InBrowser(account==""?app.AcquireTokenInteractive(scopes).WithPrompt(Prompt.SelectAccount):app.AcquireTokenInteractive(scopes).WithLoginHint(account),ct);
        return new(Client,async cancel=>(await app.AcquireTokenSilent(scopes,login.Account).ExecuteAsync(cancel)).AccessToken,login.Account.Username,sendAs);
    }

    internal static object Body(string to,string name,CustomerEmail email,string sendAs)
    {
        object Address(string address,string shown)=>new{emailAddress=shown==""?(object)new{address}:new{address,name=shown}};
        var message=new Dictionary<string,object>{["subject"]=email.Subject,["body"]=new{contentType="HTML",content=email.Html(email.Look.Logo==""?"":"cid:"+CustomerEmail.LogoId)},["toRecipients"]=new[]{Address(to,name)}};
        if(sendAs!="")message["from"]=Address(sendAs,"");
        if(email.Look.Logo!="")message["attachments"]=new[]{new Dictionary<string,object>{["@odata.type"]="#microsoft.graph.fileAttachment",["name"]="logo.png",["contentType"]="image/png",["contentId"]=CustomerEmail.LogoId,["isInline"]=true,["contentBytes"]=email.Look.Logo}};
        return new{message,saveToSentItems=true};
    }

    public async Task Send(string to,string name,CustomerEmail email,CancellationToken ct)
    {
        for(int attempt=0;;attempt++)
        {
            string access;
            try{access=await token(ct);}
            catch(MsalException){throw new MailError("The mailbox sign-in ended. Sign in again.",stop:true);}
            using var request=new HttpRequestMessage(HttpMethod.Post,"https://graph.microsoft.com/v1.0/me/sendMail"){Content=JsonContent.Create(Body(to,name,email,sendAs))};
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",access);
            HttpResponseMessage response;
            // From here on, Microsoft may have the email even if the answer never arrives.
            try{response=await http.SendAsync(request,ct);}
            catch(HttpRequestException ex) when(ex.InnerException is SocketException){throw new MailError("Microsoft Graph couldn’t be reached. Check your connection.",stop:true);}
            catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException){throw new MailError("No answer from Microsoft. Look in Sent items before you send it again.",true,ct.IsCancellationRequested);}
            using(response)
            {
                if(response.StatusCode==HttpStatusCode.Accepted)return;
                if(response.StatusCode==HttpStatusCode.TooManyRequests && attempt<4)
                {
                    // A refused request wasn't sent, so this can't make a second email.
                    var wait=response.Headers.RetryAfter?.Delta??TimeSpan.FromSeconds(20);
                    await Task.Delay(wait>TimeSpan.FromMinutes(2)?TimeSpan.FromMinutes(2):wait,ct);
                    continue;
                }
                string code="";
                try{code=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("error").GetProperty("code").GetString()??"";}
                catch(Exception ex) when(ex is JsonException or KeyNotFoundException or InvalidOperationException or HttpRequestException){}
                throw Explain((int)response.StatusCode,code);
            }
        }
    }

    MailError Explain(int status,string code)=>code switch{
        "ErrorSendAsDenied"=>new($"{account} isn’t allowed to send as {sendAs}. An Exchange admin can give this account Send As on that mailbox. It can take up to an hour.",stop:true),
        "MailboxNotEnabledForRESTAPI" or "MailboxNotSupportedForRESTAPI" or "ErrorMailboxNotFound"=>new($"{account} has no Microsoft 365 mailbox. Sign in with an account that has one.",stop:true),
        "ErrorExceededMessageLimit" or "ErrorMessageSubmissionBlocked" or "ErrorQuotaExceeded"=>new("This mailbox reached its sending limit. Try the rest tomorrow.",stop:true),
        "ErrorInvalidRecipients"=>new("The mailbox didn’t accept this address."),
        _=>status switch{
            401 or 403=>new("The mailbox refused to send. Check that Mail.Send is approved for this app.",stop:true),
            429=>new("Microsoft is still asking to slow down. Try the rest later.",stop:true),
            >=500=>new("Microsoft had a problem. Look in Sent items before you send it again.",true),
            _=>new($"The mailbox didn’t accept this email ({status}{(code==""?"":" "+code)}).")}};
}

// Any other mail server that takes a user name and a password. The connection is always encrypted.
internal sealed class SmtpMailer:IMailer
{
    readonly SmtpClient smtp;
    readonly MailSettings settings;
    public string Sender=>settings.From;

    internal SmtpMailer(MailSettings settings,SecureString? password,bool encrypted=true)
    {
        this.settings=settings;
        smtp=new(settings.Server,settings.Port){EnableSsl=encrypted,DeliveryMethod=SmtpDeliveryMethod.Network,UseDefaultCredentials=false};
        if(settings.User!="")smtp.Credentials=new NetworkCredential(settings.User,password);
    }
    public void Dispose()=>smtp.Dispose();

    internal static string? Issue(MailSettings s)=>Uri.CheckHostName(s.Server)==UriHostNameType.Unknown?"Enter the mail server":
        s.Port==465?"Use port 587. This app can’t use port 465":s.Port is <1 or >65535?"Enter the port, usually 587":
        !IsAddress(s.From)?"Enter the address to send from":null;
    internal static bool IsAddress(string text)=>MailAddress.TryCreate(text,out var address) && address.Address==text && address.Host.Contains('.');

    internal static MailMessage Message(MailSettings settings,string to,string name,CustomerEmail email)
    {
        var message=new MailMessage(new MailAddress(settings.From,settings.FromName==""?email.Look.Company:settings.FromName,Encoding.UTF8),new MailAddress(to,name,Encoding.UTF8))
            {Subject=email.Subject,SubjectEncoding=Encoding.UTF8,Body=email.Text(),BodyEncoding=Encoding.UTF8};
        var html=AlternateView.CreateAlternateViewFromString(email.Html(email.Look.Logo==""?"":"cid:"+CustomerEmail.LogoId),Encoding.UTF8,MediaTypeNames.Text.Html);
        if(email.Look.Logo!="")
            html.LinkedResources.Add(new LinkedResource(new System.IO.MemoryStream(Convert.FromBase64String(email.Look.Logo)),"image/png"){ContentId=CustomerEmail.LogoId,TransferEncoding=TransferEncoding.Base64});
        message.AlternateViews.Add(html);
        return message;
    }

    public async Task Send(string to,string name,CustomerEmail email,CancellationToken ct)
    {
        using var message=Message(settings,to,name,email);
        using var patience=CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(TimeSpan.FromSeconds(60));
        try{await smtp.SendMailAsync(message,patience.Token);}
        catch(OperationCanceledException){throw new MailError("No answer from the mail server. This one may have been sent.",true,true);}
        catch(SmtpFailedRecipientException){throw new MailError("The mail server didn’t accept this address.");}
        catch(SmtpException ex){throw Explain(ex);}
    }

    static MailError Explain(SmtpException ex)
    {
        for(Exception? inner=ex;inner!=null;inner=inner.InnerException)
        {
            if(inner is SocketException)return new("The mail server couldn’t be reached. Check its name and port.",stop:true);
            if(inner is AuthenticationException)return new("The mail server has no certificate that this computer trusts, so nothing was sent.",stop:true);
        }
        string said=ex.Message;
        if(said.Contains("5.7.57") || said.Contains("5.7.139") || said.Contains("5.7.8") || said.Contains("authenticat",StringComparison.OrdinalIgnoreCase))
            return new("The mail server didn’t accept the user name and password. Some providers need an app password. Microsoft 365 is turning passwords off, so use the Microsoft 365 option for it.",stop:true);
        if(said.Contains("secure connection",StringComparison.OrdinalIgnoreCase))return new("The mail server doesn’t offer an encrypted connection on this port. Use port 587.",stop:true);
        if(said.Contains("5.7.60") || ex.StatusCode==SmtpStatusCode.MailboxNameNotAllowed)return new("The mail server doesn’t let this user send from this address.",stop:true);
        return ex.StatusCode==SmtpStatusCode.GeneralFailure?new("The connection broke. This one may have been sent.",true,true):new($"The mail server refused this email ({(int)ex.StatusCode}).");
    }
}

// One line of a run. Waiting stays when the run was stopped before this person's turn.
internal sealed class MailRow(EmailReader reader)
{
    internal const string Waiting="Not sent",Sent="Sent",Failed="Failed",Unknown="Unknown";
    internal EmailReader Reader=>reader;
    internal string Status {get;set;}=Waiting;
    internal string Detail {get;set;}="";
}

internal static class MailRun
{
    // Exchange Online takes 30 emails a minute. Slower than that is also kinder to other servers.
    internal static readonly TimeSpan Pause=TimeSpan.FromSeconds(2.2);

    // One email for each person. Nobody is sent a second one: an email that may have left is never repeated.
    internal static async Task Run(IMailer mailer,MailRow[] rows,Func<EmailReader,CustomerEmail> write,Action<MailRow,int> report,CancellationToken ct,TimeSpan? pause=null)
    {
        int done=0;
        foreach(var row in rows.Where(r=>r.Status is MailRow.Waiting or MailRow.Failed).ToArray())
        {
            if(done>0)await Task.Delay(pause??Pause,ct);
            ct.ThrowIfCancellationRequested();
            (row.Status,row.Detail)=(MailRow.Unknown,"The app was stopped while this was being sent.");
            try
            {
                await mailer.Send(row.Reader.Email,row.Reader.Greeting,write(row.Reader),ct);
                (row.Status,row.Detail)=(MailRow.Sent,"");
                Log.Info("Email",$"{done+1} sent");
            }
            catch(MailError error)
            {
                (row.Status,row.Detail)=(error.Unsure?MailRow.Unknown:MailRow.Failed,error.Message);
                Log.Warn("Email",$"{done+1} {(error.Unsure?"may have been sent":"not sent")}  {Log.Clean(error.Message)}");
                report(row,++done);
                if(error.Stop)throw;
                continue;
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested)
            {
                // Stopped while waiting for a sign-in or a slow-down, before the email left.
                (row.Status,row.Detail)=(MailRow.Waiting,"");
                throw;
            }
            report(row,++done);
        }
    }
}
