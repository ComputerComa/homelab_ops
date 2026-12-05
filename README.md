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
