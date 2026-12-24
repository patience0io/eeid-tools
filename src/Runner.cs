namespace Eeid;

public record FlowCheck(Guid Id, Goal Goal, bool Otp, bool Password)
{
    public string Target => Goal == Goal.ToOtp ? "email OTP" : "password";
    public bool Matches => Otp != Password && (Goal == Goal.ToOtp ? Otp : Password);
    public string Summary => Otp == Password ? "No single local provider confirmed" :
        $"Flow offers {(Otp ? "email OTP" : "password")} for sign-up";

    public Result Assess(Person p, Guid? existing) => existing.HasValue
        ? new(p, "Review", p.SourceObjectId.HasValue ? $"ID matched • review the change to {Target}" : $"Target {Target} • assessment only", existing)
        : Matches ? new(p, "Sign-up", $"No match - test {Target} self-sign-up")
                  : new(p, "Check flow", $"No match - verify {Target} provider before inviting");
}

public sealed class Runner(IDirectory directory, FlowCheck? flow = null)
{
    const string PasswordNote="Sets a password with Forgot password";
    // A wave shares one cooldown. Never queue the entire file as independent tasks.
    public Task Run(Result[] rows, bool apply, Action<int, int> progress, CancellationToken ct)
    {
        if (flow != null && apply) throw new InvalidOperationException("Sign-in assessment is read-only.");
        return Waves(rows, r => r.Status == (apply ? "Ready" : "Unchecked"),
            r => Process(r.Person, apply, ct), progress, ct);
    }

    internal static async Task Waves<T>(T[] rows, Func<T, bool> eligible,
        Func<T, Task<(T row, TimeSpan? retry)>> process, Action<int,int> progress, CancellationToken ct)
    {
        var queue = new Queue<(int index, int attempt)>();
        for (int i = 0; i < rows.Length; i++)
            if (eligible(rows[i])) queue.Enqueue((i, 0));
        var total = queue.Count;
        int width = 2;
        while (queue.Count > 0 && !ct.IsCancellationRequested)
        {
            var wave = queue.Take(width).ToArray();
            foreach (var _ in wave) queue.Dequeue();
            var results = await Task.WhenAll(wave.Select(item => process(rows[item.index])));
            var delay = TimeSpan.Zero;
            bool slow = false;
            for (int i = 0; i < wave.Length; i++)
            {
                var (index, attempt) = wave[i];
                var (result, retry) = results[i];
                rows[index] = result;
                if (retry == null) continue;
                slow = true;
                var pause = retry.Value > TimeSpan.Zero ? retry.Value :
                    TimeSpan.FromSeconds((1 << attempt) + Random.Shared.NextDouble());
                if (pause > delay) delay = pause;
                if (attempt < 4) queue.Enqueue((index, attempt + 1));
            }
            progress(total - queue.Count, total);
            width = slow ? Math.Max(1, width / 2) : Math.Min(8, width + 1);
            if (queue.Count > 0 && delay > TimeSpan.Zero)
            {
                try { await Task.Delay(delay, ct); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    async Task<(Result row, TimeSpan? retry)> Process(Person p, bool apply, CancellationToken ct)
    {
        bool sending = false;
        try
        {
            var existing = await directory.Match(p, ct);
            if (flow!=null && p.SourceObjectId.HasValue && p.SourceObjectId!=existing)
                return (new(p,"Blocked","ObjectId does not match the email identity"),null);
            if (flow!=null && p.SourceObjectId.HasValue && directory is Graph graph)
            {
                if(!flow.Matches)return (new(p,"Blocked","Verify tenant provider and target flow",existing),null);
                var (issue,same)=await graph.CheckSource(p,flow.Goal,ct);
                if(issue!=null)return (new(p,"Blocked",issue,existing),null);
                return (new(p,"Ready",flow.Goal==Goal.ToOtp?"Keeps the ID • loses the password and passkeys":
                    same?"Keeps the ID • sets a new password":"New ID • original disabled • groups after MFA",existing),null);
            }
            if (flow != null) return (flow.Assess(p, existing), null);
            if (existing.HasValue) return (new(p, "Existing", "Skipped identity match", existing), null);
            if (!apply) return (new(p, "Ready", p.AccountType switch {
                "EmailOTP"=>"Signs in with an email code", "Federated"=>$"Workforce • {p.SourceDomain}",
                _=>PasswordNote }), null);
            ct.ThrowIfCancellationRequested();
            sending = true;
            var id = await directory.Create(p,ct);
            if (p.AccountType=="Password") return (new(p,"Created",PasswordNote,id),null);
            return (new(p, "Created", $"{p.AccountType} • verify sign-in", id), null);
        }
        catch (UsernamePendingError e) { return (new(p,"Created","Username not confirmed yet • check it in Entra",e.Id),null); }
        catch (NotSentException) { return (new(p,"Ready","Stopped before sending"),null); }
        catch (GraphError e) when (e.Status == 429 || (!sending && e.Status is 408 or >= 500))
        {
            return (new(p, "Deferred", $"HTTP {e.Status} - recheck before retry"), e.Wait ?? TimeSpan.Zero);
        }
        catch (GraphError e) when (e.Status is >= 400 and < 500 and not 408)
        {
            var tip = e.Status switch
            {
                401 or 403 => "Reconnect and verify consent and role",
                409 => "Check conflicting identities",
                _ => "Check attributes and directory conflicts"
            };
            return (new(p, "Failed", $"HTTP {e.Status} - {tip}"), null);
        }
        catch (Exception e)
        {
            // No response bodies, exception messages or credential material in results.
            if (sending) return (new(p, "Unknown", "Verify in tenant before rerunning"), null);
            if (ct.IsCancellationRequested) return (Result.Pending(p), null);
            if (e is System.Net.Http.HttpRequestException or OperationCanceledException)
                return (new(p, "Deferred", "Network error - retry preview"), TimeSpan.Zero);
            return (new(p, "Failed", "Directory check failed - reconnect and retry"), null);
        }
    }
}
