using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Telemetry;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Wip.Factory.Host.Factory;

/// <summary>
/// Loopback-only browser adapter over the actual operator runtime. It owns no work state, acceptance
/// decisions or model execution policy. The run operation uses the production CLI composition path.
/// </summary>
public static class FactoryOperatorUi
{
    public static async Task<int> RunAsync(string[] args)
    {
        var repo = Option(args, "--repo");
        var control = Option(args, "--control-root");
        if (repo is null || !int.TryParse(Option(args, "--port"), out var port) || port is < 1024 or > 65535)
        {
            await Console.Error.WriteLineAsync("usage: factory ui --repo <dir> [--control-root <dir>] --port <port>");
            return FactoryCli.Usage;
        }

        var (root, error) = FactoryControlRoot.Resolve(repo, control);
        if (root is null || !Directory.Exists(root.TargetRepository))
        {
            await Console.Error.WriteLineAsync(error ?? "target-repository-not-found");
            return FactoryCli.Refused;
        }

        string origin = $"http://127.0.0.1:{port}";
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        // Capture once in this UI process before web configuration, Git or generated builds inherit the environment.
        var credentials = DeepSeekCredentials.Load();
        Environment.SetEnvironmentVariable("DEEPSEEK_API_KEY", null);
        Environment.SetEnvironmentVariable("DEEPSEEK_BASE_URL", null);
        var builder = WebApplication.CreateBuilder(Array.Empty<string>());
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));
        await using var app = builder.Build();

        // Browser requests cannot choose repositories, control roots, CLI commands or file paths.
        // Reject DNS rebinding and cross-origin write requests; no CORS or remote binding.
        app.Use(async (context, next) =>
        {
            var address = context.Connection.RemoteIpAddress;
            if (address is null || !IPAddress.IsLoopback(address) ||
                context.Request.Host.Host != "127.0.0.1" || context.Request.Host.Port != port)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Content-Security-Policy"] =
                "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'";
            if (HttpMethods.IsPost(context.Request.Method) &&
                (context.Request.Headers["Origin"] != origin || context.Request.Headers["X-Factory-Token"] != token))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next(context);
        });

        app.MapGet("/", () => Results.Content(Html.Replace("__TOKEN__", token, StringComparison.Ordinal),
            "text/html; charset=utf-8"));
        app.MapGet("/api/status", async () =>
            Results.Json(await new FactoryRuntime(root).StatusAsync()));

        app.MapPost("/api/submit", async (SubmitInput input) =>
        {
            if (string.IsNullOrWhiteSpace(input.Requirement))
                return Results.BadRequest(new { accepted = false, errors = new[] { "requirement-required" } });
            if (input.Requirement.Length > 131072 || (input.AcceptanceContract?.Length ?? 0) > 131072)
                return Results.BadRequest(new { accepted = false, errors = new[] { "requirement-too-large" } });
            var result = await new FactoryRuntime(root).SubmitAsync(input.Requirement,
                acceptanceContractJson: input.AcceptanceContract);
            return Results.Json(result, statusCode: result.Accepted ? 200 : 422);
        });

        app.MapGet("/api/contract/{id}", async (string id) =>
        {
            var (proposal, refusal) = await new FactoryRuntime(root).ContractShowAsync(id);
            return proposal is null ? Results.Json(new { error = refusal }, statusCode: 404) : Results.Json(proposal);
        });

        app.MapGet("/api/review/{id}", async (string id) =>
        {
            var runtime = new FactoryRuntime(root);
            var events = await runtime.EventsAsync(id);
            var review = events.LastOrDefault(e => e.Type is OperatorEvents.ReviewAccepted or OperatorEvents.ReworkRequested or OperatorEvents.StageFailed);
            if (review is null)
                return Results.Json(new { error = "no-review-to-approve" }, statusCode: 404);
            var evidence = new ReviewEvidenceStore(Path.Combine(root.Root, "verify", "review-evidence.log")).ReadFor(id);
            if (review.Type != OperatorEvents.ReviewAccepted)
                return Results.Json(new { rejected = true, reason = review.Data.GetValueOrDefault("rejectReason"),
                    headSha = review.Data.GetValueOrDefault("headSha"), evidenceDigest = review.Data.GetValueOrDefault("evidenceDigest"),
                    desktopRepair = review.Data.TryGetValue("desktopRepair", out var diagnostic)
                        ? System.Text.Json.JsonSerializer.Deserialize<DesktopRepair>(diagnostic) : null,
                    evidence });
            return Results.Json(new { review = review.Data, evidence });
        });

        app.MapPost("/api/contract/approve", async (ApprovalInput input) =>
        {
            var (ok, refusal) = await new FactoryRuntime(root).ContractApproveAsync(input.WorkItemId, input.Digest);
            return Results.Json(new { ok, error = refusal }, statusCode: ok ? 200 : 422);
        });

        app.MapPost("/api/review/approve", async (ApprovalInput input) =>
        {
            var (ok, refusal) = await new FactoryRuntime(root).ApproveMergeAsync(input.WorkItemId, input.Digest);
            return Results.Json(new { ok, error = refusal }, statusCode: ok ? 200 : 422);
        });

        app.MapGet("/api/failure/{id}", async (string id) =>
        {
            var events = await new FactoryRuntime(root).EventsAsync(id);
            var failure = events.LastOrDefault();
            var command = events.LastOrDefault(e => e.Type == OperatorEvents.ImplementationRequested);
            if (failure?.Type != OperatorEvents.StageFailed || command is null || failure.CausationId != command.Id
                || failure.Source != "factory.dispatch-worker")
                return Results.Json(new { error = "no-current-implementation-failure" }, statusCode: 404);
            var store = new LocalAgentSessionTraceStore(Path.Combine(root.Root, "telemetry"));
            var history = await store.QueryAsync(new WorkItemId(id));
            var observations = history.Where(t => t.RecordedAtUtc >= command.TimeUtc && t.RecordedAtUtc <= failure.TimeUtc)
                .Select(t => new { session = t.SessionId.Value, t.Outcome, t.FailureCategory, t.Summary });
            var remaining = int.TryParse(command.Data.GetValueOrDefault("implementationRetryCount", "0"),
                System.Globalization.CultureInfo.InvariantCulture, out var used) && used >= 0
                ? Math.Max(0, FactoryStageDispatchHandler.ImplementationRetryBudget - used) : 0;
            return Results.Json(new { workItemId = id, failureId = failure.Id.Value,
                category = failure.Data.GetValueOrDefault("failureCategory"),
                contractDigest = command.Data.GetValueOrDefault("contractDigest"), observations, remaining });
        });
        app.MapPost("/api/retry", async (RetryInput input) =>
        {
            if (string.IsNullOrWhiteSpace(input.WorkItemId) || !Guid.TryParseExact(input.FailureId, "N", out _))
                return Results.BadRequest(new { error = "invalid-failure-reference" });
            var (ok, reason) = await new FactoryRuntime(root).RetryImplementationAsync(input.WorkItemId,
                new FactoryEventId(input.FailureId), input.ContractDigest);
            return Results.Json(new { ok, error = reason, input.FailureId }, statusCode: ok ? 200 : 422);
        });

        app.MapPost("/api/run", async () =>
        {
            using var output = new StringWriter();
            using var diagnostics = new StringWriter();
            var code = await FactoryCli.RunAsync(
                ["--until-idle", "--json", "--repo", root.TargetRepository, "--control-root", root.Root],
                output, diagnostics, true, credentials, pauseOnRework: true);
            return Results.Json(new { exitCode = code, output = output.ToString(), diagnostics = diagnostics.ToString() },
                statusCode: code == FactoryCli.Ok ? 200 : 422);
        });

        await app.RunAsync();
        return FactoryCli.Ok;
    }

    private static string? Option(string[] args, string name)
    {
        for (var index = 2; index + 1 < args.Length; index++)
            if (args[index] == name) return args[index + 1];
        return null;
    }

    public sealed record SubmitInput(string Requirement, string? AcceptanceContract);
    public sealed record RetryInput(string WorkItemId, string FailureId, string ContractDigest);
    public sealed record ApprovalInput(string WorkItemId, string Digest);

    private const string Html = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Factory Operator</title><style>
        :root{color-scheme:light dark;font-family:system-ui,sans-serif}body{margin:0 auto;max-width:1100px;padding:2rem}
        h1{margin:0 0 1.4rem}section{border:1px solid #8886;border-radius:10px;padding:1.2rem;margin:1rem 0}
        label{display:block;margin:.8rem 0 .25rem;font-weight:600}textarea,input{box-sizing:border-box;width:100%;padding:.6rem;font:inherit}
        button{margin:.5rem .4rem .4rem 0;padding:.65rem .85rem;font:inherit;cursor:pointer}button:disabled{cursor:wait}
        pre{overflow:auto;white-space:pre-wrap;overflow-wrap:anywhere;min-height:1.2rem;border-left:3px solid #8887;padding:.6rem}
        table{width:100%;border-collapse:collapse}th,td{text-align:left;border-bottom:1px solid #8885;padding:.45rem;overflow-wrap:anywhere}
        </style></head><body>
        <h1>Factory Operator</h1>
        <section><h2>Submit requirement</h2><label for="requirement">Requirement</label>
        <textarea id="requirement" rows="10" required></textarea>
        <label for="contract-input">Acceptance contract JSON (when applicable)</label><textarea id="contract-input" rows="4"></textarea>
        <button id="submit">Submit task</button><pre id="submission-result" role="status" aria-live="polite"></pre></section>
        <section><h2>Work items</h2><button id="run">Run until idle</button><button id="refresh">Refresh status</button>
        <p id="run-state" role="status">Idle</p><pre id="run-result"></pre><p id="status-message" role="status"></p>
        <table><thead><tr><th>Work item</th><th>State</th><th>Version</th><th>Last failure</th></tr></thead><tbody id="items"></tbody></table></section>
        <section><h2>Inspect and approve</h2><label for="work-item">Work item ID</label><input id="work-item"/>
        <button id="show-failure">Show implementation failure</button><pre id="failure"></pre>
        <button id="retry" disabled>Retry implementation</button><pre id="retry-result" role="status"></pre>
        <button id="show-contract">Show contract</button><button id="show-review">Show review</button><pre id="evidence"></pre>
        <label for="digest">Exact inspected digest</label><input id="digest" autocomplete="off"/>
        <button id="approve-contract">Approve contract</button><button id="approve-review">Approve merge</button>
        <pre id="approval-result" role="status"></pre></section>
        <script>
        const token = '__TOKEN__';
        const byId = id => document.getElementById(id);
        async function api(url, body) {
          const options = body === undefined ? {} : {method:'POST',headers:{'Content-Type':'application/json','X-Factory-Token':token},body:JSON.stringify(body)};
          const response = await fetch(url, options);
          let data; try {data=await response.json()} catch {data={error:'HTTP '+response.status}}
          return {status:response.status,data};
        }
        const show = (id,data) => byId(id).textContent=JSON.stringify(data,null,2);
        async function refresh() {
          try {
            const result=await api('/api/status');
            if(result.status!==200 || !Array.isArray(result.data)){show('status-message',result.data);return}
            const rows=result.data.map(item=>{
              const row=document.createElement('tr');
              for(const value of [item.workItemId,item.state,item.version,item.lastFailure||'']){
                const cell=document.createElement('td');cell.textContent=value;row.append(cell);
              }
              return row;
            });
            byId('items').replaceChildren(...rows);byId('status-message').textContent=rows.length?'':'No work items';
          }catch(error){byId('status-message').textContent=String(error)}
        }
        byId('submit').onclick=async()=>{
          byId('submit').disabled=true;byId('submission-result').textContent='Submitting…';
          try{
            const result=await api('/api/submit',{requirement:byId('requirement').value,acceptanceContract:byId('contract-input').value||null});
            show('submission-result',result.data);
            if(result.data.accepted)byId('work-item').value=result.data.workItemId;
            await refresh();
          }catch(error){byId('submission-result').textContent=String(error)}
          finally{byId('submit').disabled=false}
        };
        byId('run').onclick=async()=>{
          byId('run').disabled=true;byId('run-state').textContent='Running';
          try{const result=await api('/api/run',{});show('run-result',result.data);byId('run-state').textContent=result.status===200?'Run returned — inspect durable states':'Run refused';}
          catch(error){byId('run-state').textContent=String(error)}
          finally{byId('run').disabled=false;await refresh()}
        };
        byId('refresh').onclick=refresh;
        let inspected=null;
        const clearFailure=()=>{inspected=null;byId('retry').disabled=true;byId('failure').textContent='';byId('retry-result').textContent=''};
        byId('work-item').oninput=clearFailure;
        byId('show-failure').onclick=async()=>{
          clearFailure();
          const id=byId('work-item').value;
          try{
            const result=await api('/api/failure/'+encodeURIComponent(id));
            if(id!==byId('work-item').value)return;
            show('failure',result.data);
            if(result.status===200 && result.data.remaining>0 && result.data.workItemId===id){
              inspected=result.data;byId('retry').disabled=false;
            }
          }catch(e){byId('failure').textContent=String(e)}
        };
        byId('retry').onclick=async()=>{
          if(!inspected || inspected.workItemId!==byId('work-item').value)return;
          const {workItemId,failureId,contractDigest}=inspected;
          inspected=null;byId('retry').disabled=true;
          try{show('retry-result',(await api('/api/retry',{workItemId,failureId,contractDigest})).data);await refresh()}
          catch(e){byId('retry-result').textContent=String(e)}
        };
        for(const kind of ['contract','review']){
          byId('show-'+kind).onclick=async()=>{
            try{
              show('evidence',{loading:true,kind});
              show('evidence',(await api('/api/'+kind+'/'+encodeURIComponent(byId('work-item').value))).data)
            }
            catch(error){byId('evidence').textContent=String(error)}
          };
          byId('approve-'+kind).onclick=async()=>{
            try{const result=await api('/api/'+kind+'/approve',{workItemId:byId('work-item').value,digest:byId('digest').value});show('approval-result',result.data);await refresh()}
            catch(error){byId('approval-result').textContent=String(error)}
          };
        }
        refresh();setInterval(refresh,2000);
        </script></body></html>
        """;
}
