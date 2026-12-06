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
| `list_open_incidents` | Optional `offset`, `limit` |
| `get_incident` | `incidentId` (UUID), optional `afterEntryId`, `limit` |
| `open_incident` | `incidentId` (UUID), `title`, `summary` |
| `append_incident_step` | `incidentId`, `operationId` (UUID), `section` (Investigation, Remediation, or Verification), `action`, `result` |
| `resolve_incident` | `incidentId`, `operationId` (UUID), `summary` |

The read tools default to 20 results per page and accept limits from 1 to 50. Continue with `nextOffset` for open incidents or `nextAfterEntryId` for incident entries.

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

## Junctio OAuth

Set `McpOAuth__Issuer` to the trusted HTTPS origin that serves LabOps, `McpOAuth__JunctioOrigin` to Junctio's HTTPS origin, and `McpOAuth__TrustedProxy` to the address of the TLS reverse proxy. Set `McpOAuth__CertificatePath` to a persistent PKCS#12 file with an RSA signing and encryption key readable by the LabOps service account. Use `McpOAuth__CertificatePassword` if the file is password-protected. The reverse proxy must forward the HTTPS scheme. Keep the signing key and SQLite database across deployments.

In Junctio, set the upstream URL to the HTTPS LabOps origin plus `/mcp`, select OAuth, leave the client ID and secret blank, and authorize with a LabOps operator account. LabOps permits dynamic registration for Junctio's upstream callback and restricts the resulting credentials to its MCP resource. Existing static agent tokens remain available.

## Phone approvals

The Android companion shows **Approve** and **Deny** in the notification tray on Android 12 or newer. The phone must have a screen lock. LabOps delivers pending manual requests through Firebase Cloud Messaging. The approval and audit trail live in LabOps.

1. In Firebase, register an Android app with package ID `cc.wslp.labops`. Download its `google-services.json` to `mobile/android/app/`.
2. On the LabOps server, enable the FCM API for that project and configure `MobilePush__FirebaseProjectId` with its project ID. Give the service Application Default Credentials authorized to send FCM messages for that project. For a service-account key file, set `GOOGLE_APPLICATION_CREDENTIALS` to its path and restrict it to the LabOps service account.
3. Open `mobile/android` in Android Studio with the API 37 SDK. Build the APK with `gradlew.bat :app:assembleDebug` on Windows or `sh gradlew :app:assembleDebug` on Linux/macOS. Install `app/build/outputs/apk/debug/app-debug.apk`.
4. In LabOps, open **Approvals → Approval devices** and create a pairing code. In **LabOps Approvals**, tap **Scan pairing QR code**, check the HTTPS address, and tap **Pair phone**. You can also enter the code and HTTPS address manually. Allow notifications when Android prompts you. Use the same web page to revoke a phone.

Each notification represents one request. For a long request, tap the notification to read the full details in LabOps. Keep credentials and other secrets out of request reasons and arguments because short request details are included in the push.

### Request a decision from n8n

After your workflow determines that an update needs review, submit it with an HTTP Request node using the n8n LabOps token as bearer authentication. Use the incident UUID from `open_incident`. Save the same request UUID, target, and version information with that workflow execution.

```json
{
  "requestId": "7bf8a6a2-fd38-4fe8-b28a-ee5979e42317",
  "incidentId": "b0ef4ed6-049b-4494-a3b4-e38caede9e35",
  "target": "immich",
  "action": "apply-update",
  "arguments": ["v1.2.3", "v1.2.4"],
  "reason": "The v1.2.4 release notes mention a database migration."
}
```

Send the JSON to `POST /api/external-approvals`. An identical retry returns the existing request. Use `GET /api/external-approvals/{requestId}` with the same token to read `Pending`, `Approved`, `Denied`, or `Expired`. An n8n Wait node can pause that specific execution between status reads. Pending requests expire in 24 hours. After approval, n8n checks that the saved update is still the one to apply and honors the maintenance window before calling Arcane.

### Receive Hermes approval decisions

Set `ApprovalWebhook__HermesUrl` to the exact callback URL reachable from LabOps. Use HTTPS for remote endpoints. The trusted private Hermes gateway may use HTTP. After creating an SSH action request, Hermes calls `register_webhook` (shown in Junctio as `lab_ops__register_webhook`) with UUIDs `registrationId` and `requestId`, the configured `url`, its signing `secret`, and `expiresUtc`. Reuse the same inputs on retry. Set the registration expiry to the earlier of the request expiry plus 15 minutes or one hour from now.

LabOps sends one `ssh_action.decided` event using schema `homelab-ops/webhook/v1` for the registered request. The event reports an `approved`, `denied`, or `expired` decision. It is sent independently of execution, with `finishedUtc` and `outcome` set to null. Read execution status through `get_ssh_action_status`.

Verify `X-Webhook-Signature-V2` against the lowercase hex HMAC-SHA256 of the UTF-8 `X-Webhook-Timestamp` header (Unix seconds), a period, and the raw request body. Use the UTF-8 signing secret as the key. A 2xx response consumes the registration. A 200 response with `{"status":"ignored"}` is logged as a contract error and is terminal. Other responses and network failures retry with backoff until expiry.

Set `IncidentActors__HermesOAuthActor` to the authenticated Hermes OAuth actor identifier to display **Hermes** in the journal and authorize webhook registration for that identity.

### Send approval alerts to Telegram

Set `ApprovalTelegram__BotToken` and `ApprovalTelegram__ChatId` in the LabOps service's private environment file. Start a private chat with the bot before sending alerts. LabOps uses the HTTPS OAuth issuer for the review link, or `ApprovalTelegram__PublicUrl` if configured. In a private bot chat, Telegram messages include **Yes** and **No** buttons for short requests. LabOps accepts taps only from the configured Telegram account. Longer requests must be opened in LabOps for approval. Use a dedicated bot so LabOps can receive button taps without another client consuming them.

After verifying Telegram delivery, clear `MobilePush__FirebaseProjectId` to stop sending approval notifications to the Android companion.

### Artemis health checks

The `labops` SSH target uses [a forced entry point](deploy/labops-health-check.py) on its own container. The configured actions accept an empty arguments array and run automatically.

| Action | Check |
| --- | --- |
| `service-status` | The `homelab-ops.service` systemd unit is active |
| `web-listener-check` | The LabOps listener on `10.0.10.12:8080` accepts a TCP connection |
| `disk-space-check` | The root filesystem has at least 10% space available |

Call `request_ssh_action` with target `labops`, one of the action names above, and an existing incident ID. Read the check result with `get_ssh_action_status`.
