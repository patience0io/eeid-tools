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
    // Entra has no room left, so nobody after this one can be created either.
    internal const string Full="The tenant is full";
    // Runs while everyone in the tenant is read once, which is faster for a large file.
    internal Action<int, int>? Reading { get; init; }
    // Told about each account as soon as it exists.
    internal Action<Result>? Saved { get; init; }

    public async Task Run(Result[] rows, bool apply, Action<int, int> progress, CancellationToken ct) => await Run(rows, apply, progress, ct, int.MaxValue);

    internal async Task<Outcome> Run(Result[] rows, bool apply, Action<int, int> progress, CancellationToken ct, int most)
    {
        if (flow != null && apply) throw new InvalidOperationException("Sign-in assessment is read-only.");
        bool Eligible(Result r) => r.Status == (apply ? "Ready" : "Unchecked");
        if (directory is not Graph graph)
        {
            await Waves(rows, Eligible, r => Process(r, apply, ct), progress, ct);
            return new();
        }
        using var everyone = apply ? null : await graph.ReadEveryone(rows.Count(Eligible), rows.Where(Eligible).SelectMany(r => Questions(r.Person, graph.Tenant)),
            flow == null ? [] : Graph.SourceFields, Reading ?? progress, ct);
        return await Crowd.Run(graph, rows, Eligible, r => Process(r, apply, ct), progress, ct,
            r => r.Status is "Failed" or "Deferred" or "Unknown" || r.Detail == HalfNote, r => r.Detail.StartsWith(Full, StringComparison.Ordinal) ? Full + ". Ask Microsoft Support for more room, then check the file again." : null, Saved, most);
    }

    static IEnumerable<(string, string, string)> Questions(Person p, Tenant tenant)
    {
        yield return ("who", p.Email, tenant.Issuer);
        yield return ("who", p.Email, "mail");
        yield return ("mail", p.Email, "");
        if (p.Username is { } name) yield return ("who", name, tenant.Issuer);
        if (p.AccountType == "Existing" && p.SourceObjectId is { } source) yield return ("id", source.ToString(), "");
        if (p.AccountType == "Federated" && p.SourceObjectId is { } id) yield return ("who", id.ToString(), p.Issuer(tenant));
    }

    // The answer to a creation got lost. Creating again could go wrong, so only look if the account is there by now.
    async Task<Result> Settle(Person p, CancellationToken ct)
    {
        if (directory is Graph graph)
            foreach (int seconds in new[] { 2, 6, 15 })
            {
                try
                {
                    await graph.Pause(TimeSpan.FromSeconds(seconds), ct);
                    if (await directory.Match(p, ct) is { } id) return p.Later ? await ToCode(p, id) : new(p, "Created", p.AccountType == "Password" ? PasswordNote : $"{p.AccountType} • verify sign-in", id);
                }
                catch (Exception) { if (ct.IsCancellationRequested) break; }
            }
        return new(p, "Unknown", "Entra didn’t answer. Check the file again");
    }

    // A wave shares one cooldown. Never queue the entire file as independent tasks.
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

    // The account was made with a password sign-in and still has it. The next run finishes it.
    internal const string Half="Half";
    internal const string HalfNote="Made, still signs in with a password • continue to finish";

    async Task<Result> ToCode(Person p, Guid id)
    {
        // Stop doesn't end this in the middle. The account exists already.
        try { await ((Graph)directory).UseCode(id, p.Email, CancellationToken.None); }
        catch (Exception) { return new(p, "Ready", HalfNote, id); }
        return new(p, "Created", "Email code • can switch to a password later", id);
    }

    async Task<(Result row, TimeSpan? retry)> Process(Result row, bool apply, CancellationToken ct)
    {
        var p = row.Person;
        bool sending = false;
        try
        {
            if (apply && p.Later && row.Id is { } half) return (await ToCode(p, half), null);
            var existing = await directory.Match(p, ct);
            if (flow!=null && p.SourceObjectId.HasValue && p.SourceObjectId!=existing)
                return (new(p,"Blocked",directory is Graph held && await held.IsReplaced(p.SourceObjectId.Value,ct)?Switcher.Replaced:"ObjectId does not match the email identity"),null);
            if (flow!=null && p.SourceObjectId.HasValue && directory is Graph graph)
            {
                if(!flow.Matches)return (new(p,"Blocked","Verify tenant provider and target flow",existing),null);
                var (issue,outlook,noContact)=await graph.CheckSource(p,flow.Goal,ct);
                if(issue!=null)return (new(p,"Blocked",issue,existing),null);
                return (new(p,outlook.Tag,outlook.Detail,existing){NoContact=noContact},null);
            }
            if (flow != null) return (flow.Assess(p, existing), null);
            if (existing.HasValue) return (new(p, "Existing", "Skipped identity match", existing), null);
            if (!apply) return (new(p, "Ready", p.AccountType switch {
                "EmailOTP"=>"Signs in with an email code", "Federated"=>$"Workforce • {p.SourceDomain}",
                _=>PasswordNote }), null);
            ct.ThrowIfCancellationRequested();
            sending = true;
            var id = await directory.Create(p,ct);
            if (p.Later)
            {
                Saved?.Invoke(new(p, Half, HalfNote, id));
                return (await ToCode(p, id), null);
            }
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
            if (sending && e.Reason.Contains("QuotaExceeded", StringComparison.OrdinalIgnoreCase)) return (new(p, "Failed", Full), null);
            var tip = e.Status switch
            {
                401 or 403 => "Reconnect and verify consent and role",
                409 => "Check conflicting identities",
                // An address can stay reserved for an account that used it before, also when a search doesn't find it.
                400 when sending && e.Reason.Contains("proxyAddresses", StringComparison.OrdinalIgnoreCase) => "Another account still holds this address",
                _ => "Check attributes and directory conflicts"
            };
            return (new(p, "Failed", $"HTTP {e.Status} - {tip}"), null);
        }
        catch (Exception e)
        {
            // No response bodies, exception messages or credential material in results.
            if (sending) return (await Settle(p, ct), null);
            if (ct.IsCancellationRequested) return (apply ? new(p, "Ready", "Stopped before sending") : Result.Pending(p), null);
            if (e is System.Net.Http.HttpRequestException or OperationCanceledException)
                return (new(p, "Deferred", "Network error - retry preview"), TimeSpan.Zero);
            return (new(p, "Failed", "Directory check failed - reconnect and retry"), null);
        }
    }
}
