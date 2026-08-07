# antiblocker

A password-gated download proxy. You give it a URL, the server fetches the file on your
behalf, and you download it from the server — useful when the client machine cannot reach
the origin but the server can.

Built with Blazor Server on ASP.NET Core, deployed to Fly.io or Kubernetes.

## How it works

```
browser ──login──▶ Blazor Server ──HEAD/GET──▶ origin
                        │
                        ├─ SSRF allow-list check
                        ├─ stream to temp storage
                        └─ serve to the browser, expire after a TTL
```

1. **Login** — a single shared password guards the whole app. A successful login gets a
   session token held in memory.
2. **Inspect** — `DownloadProxyService` issues a `HEAD` for the target URL, falling back
   to a headers-only `GET` when the origin rejects `HEAD`, so filename, size and content
   type can be shown before committing to the transfer.
3. **Fetch** — the file is streamed with `ResponseHeadersRead` rather than buffered whole.
4. **Store** — `TempStorageService` writes it under the system temp directory with a
   random 12-character id, sanitises the filename against path traversal, and sweeps
   expired files every 30 minutes.

## Safety boundaries

**SSRF.** Both the inspect and download paths run the resolved URL through an allow-list
check before any request leaves the process. Blocked: `localhost`, `127.0.0.0/8`,
`0.0.0.0`, RFC1918 space (`10.`, `172.16–31.`, `192.168.`), link-local `169.254.` — which
covers the cloud metadata endpoint at `169.254.169.254` — plus IPv6 `::1`, `fc00:` and
`fd`. A blocked URL is logged with its reason.

**Path traversal.** Stored filenames go through `Path.GetFileName` and a further sanitise
pass before being joined to the storage path.

## Configuration

| Setting | Purpose |
|---|---|
| `AppPassword` | The single login password |

Set it through the environment or a secret store rather than `appsettings.json` — the
value in that file is committed to this repository and must be treated as public.

In Kubernetes it comes from `k8s/secret.yaml` as `APP_PASSWORD`. On Fly.io, set it with:

```bash
fly secrets set AppPassword='...'
```

## Layout

```text
Pages/Login.razor                 login screen
Pages/Index.razor                 URL entry, progress, download link
Controllers/AuthController.cs     session issue and validation
Controllers/DownloadController.cs serves stored files
Services/AuthService.cs           password check, in-memory sessions
Services/DownloadProxyService.cs  URL inspection, SSRF guard, streaming fetch
Services/TempStorageService.cs    temp file storage, sanitising, TTL sweep
k8s/                              namespace, deployment, service, ingress, secret
fly.toml                          Fly.io app definition (nrt, 512 MB, HTTPS forced)
Dockerfile                        container build
```

## Running locally

```bash
dotnet run
```

## Deploying

```bash
# Fly.io
fly deploy

# Kubernetes
kubectl apply -f k8s/
```

`k8s/ingress-ext-catchall.yaml` is an additional catch-all ingress; apply it only if you
want the app to answer on hosts not matched by `ingress.yaml`.
