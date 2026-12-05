# Homelab Ops

An append-only incident journal for Hermes and n8n. Operators sign in to a Blazor Server dashboard built with Radzen. The app uses ASP.NET Core Identity and EF Core with SQLite. Automations write through Streamable HTTP MCP at `/mcp`.

## Run locally

From the project directory with the .NET 10 SDK installed:

```powershell
dotnet user-secrets set "Operator:SetupKey" ([Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)))
dotnet run --launch-profile http
```

Open http://localhost:5263. The first visit takes you to setup, where you enter the setup key and choose the operator email and password. Use dotnet user-secrets list to retrieve the key locally. Setup signs you in and closes once the account is created. Remove the setup key after completion.

For a hosted instance, use HTTPS and set secrets through your deployment environment as `Operator__SetupKey`. Set `ConnectionStrings__DefaultConnection` to a durable SQLite file path with `Foreign Keys=True`. The default database is `homelab.db` in the working directory.

## Connect Hermes and n8n

Open **MCP tokens** in the dashboard to create a named token. Copy it when it appears. The dashboard stores hashes and cannot show existing token values. Rotation replaces the credential immediately, and revocation disables it. Existing `Agents` configuration entries are imported on startup when their names are new. After importing, you can remove those environment variables.

For Hermes, add the entry to `~/.hermes/config.yaml` and set `HOMELAB_OPS_TOKEN` in `~/.hermes/.env` to the token you created for Hermes. Use the address reachable from the machine running Hermes.

```yaml
mcp_servers:
  homelab_ops:
    url: "https://homelab.example.net/mcp"
    headers:
      Authorization: "Bearer ${HOMELAB_OPS_TOKEN}"
```

For n8n, configure the MCP Client node, or the MCP Client Tool node for an AI workflow, with the same endpoint, Streamable HTTP transport, and Bearer authentication. Use the token you created for n8n. The server records the credential name as the actor for every write.

[Hermes MCP setup](https://hermes-agent.nousresearch.com/docs/user-guide/features/mcp) · [n8n MCP Client](https://docs.n8n.io/integrations/builtin/core-nodes/n8n-nodes-langchain.mcpclient/) · [n8n MCP Client Tool](https://docs.n8n.io/integrations/builtin/cluster-nodes/sub-nodes/n8n-nodes-langchain.toolmcp/)

## Record an incident

| MCP tool | Arguments |
| --- | --- |
| `open_incident` | `incidentId` (UUID), `title`, `summary` |
| `append_incident_step` | `incidentId`, `operationId` (UUID), `section` (Investigation, Remediation, or Verification), `action`, `result` |
| `resolve_incident` | `incidentId`, `operationId` (UUID), `summary` |

Generate an incident UUID before opening it and an operation UUID for each step or resolution. Persist these IDs in the workflow and reuse them with the original arguments when retrying. An identical retry returns the original record ID. Reusing an ID with different content returns a tool error.

Use Investigation for checks and findings, Remediation for changes and their effects, and Verification for follow-up checks and observed outcomes. Resolving an incident appends a single resolution record. You can append additional evidence to a resolved incident. Operators can view all incidents after signing in. The agent endpoint exposes only the three write tools above, and SQLite rejects updates and deletes on the journal tables.

## SSH approvals

Homelab Ops is the dispatcher. Hermes submits requests through the existing `/mcp` endpoint. Hermes can call `request_ssh_action` with a new `requestId` (UUID), an existing `incidentId`, a lowercase `target` and `action`, an `arguments` array of strings, and a `reason`. Reuse the UUID and arguments if retrying. Use `get_ssh_action_status` with that UUID to check the decision and result. An operator reviews the request under **Approvals**. Requests expire after 15 minutes and the incident links to the request, decision, and result.

SSH execution is off by default. Requests submitted without an execution route can be reviewed in the UI but cannot execute, even if a route is added later. Submit a new request after configuring a route.

To connect a test LXC, install the OpenSSH client alongside the app and enroll the guest's host key in a dedicated known_hosts file. Give the app service account a dedicated private key readable only by that account. On the guest, authorize the corresponding public key for a non-root user with OpenSSH's `restrict` and a forced command. Configure the route on Homelab Ops, for example:

```json
{
  "SshExecution": {
    "Enabled": true,
    "Targets": {
      "test-lxc": {
        "Host": "10.0.10.99",
        "Port": 22,
        "User": "hermes-ops",
        "KeyFile": "/etc/homelab-ops/ssh/test-lxc",
        "KnownHostsFile": "/etc/homelab-ops/ssh/known_hosts",
        "Actions": {
          "service-status": "Automatic",
          "service-restart": "Approval"
        }
      }
    }
  }
}
```

The app sends no SSH remote command. The restricted guest entry point reads exactly one JSON line from stdin, for example:

```json
{"requestId":"097dd3d2-e24f-4855-9e5e-5fcef713f9c9","incidentId":"b0ef4ed6-049b-4494-a3b4-e38caede9e35","action":"service-status","arguments":["example.service"]}
```

The guest entry point must match action names to fixed operations, validate all arguments against its own policy, and return a meaningful exit code. It must never interpret input as shell text. Grant sudo only to the guest-side wrappers that require it. Keep the execution key private to Homelab Ops. Check that the forced command works with stdin and without a TTY before enabling execution. The application pins host keys and records exit status without retaining raw SSH output. Requests interrupted after execution starts are marked unknown and are never automatically retried. Run one Homelab Ops instance per journal database.

Phone approval notifications are a future companion-app feature. A push will link to the specific request for authenticated review. The web queue is the current approval surface.

## Junctio OAuth

Set `McpOAuth__Issuer` to the trusted HTTPS origin that serves LabOps, `McpOAuth__JunctioOrigin` to Junctio's HTTPS origin, and `McpOAuth__TrustedProxy` to the address of the TLS reverse proxy. Set `McpOAuth__CertificatePath` to a persistent PKCS#12 file with an RSA signing and encryption key readable by the LabOps service account. Use `McpOAuth__CertificatePassword` if the file is password-protected. The reverse proxy must forward the HTTPS scheme. Keep the signing key and SQLite database across deployments.

In Junctio, set the upstream URL to the HTTPS LabOps origin plus `/mcp`, select OAuth, leave the client ID and secret blank, and authorize with a LabOps operator account. LabOps permits dynamic registration for Junctio's upstream callback and restricts the resulting credentials to its MCP resource. Existing static agent tokens remain available.
