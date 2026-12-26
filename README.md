# antiblocker

[한국어](README.ko.md) · **English**

> A password-gated download proxy: give it a URL, the server fetches the file on your behalf, and you download it from the server — useful when the client machine cannot reach the origin but the server can.

![.NET](https://img.shields.io/badge/.NET-10-512BD4)
![Blazor](https://img.shields.io/badge/UI-Blazor%20Server-5C2D91)
![Deploy](https://img.shields.io/badge/deploy-Fly.io%20%7C%20Kubernetes-2496ED)

## Features

- **Shared-password login** — a successful login issues an in-memory session token.
- **Inspect before fetching** — `HEAD` (falling back to a headers-only `GET`) shows filename, size and content type first.
- **Streaming fetch** — `ResponseHeadersRead`, never buffering the whole file.
- **Temporary storage** — random 12-character ids, sanitised filenames, files expire after a TTL (sweep every 30 minutes).
- **SSRF guard** — blocks `localhost`, `127.0.0.0/8`, `0.0.0.0`, RFC1918 ranges, link-local `169.254.` (including the cloud metadata endpoint) and IPv6 `::1`, `fc00:`, `fd`; blocked URLs are logged with the reason.
- **Path-traversal protection** — stored names go through `Path.GetFileName` and a further sanitise pass.

## Architecture

```mermaid
flowchart LR
  browser[Browser] -- login --> app[Blazor Server<br/>AuthController · Index.razor]
  app --> svc[DownloadProxyService<br/>SSRF allow-list check]
  svc -- "HEAD / GET" --> origin[(Origin server)]
  svc --> tmp[TempStorageService<br/>temp dir + TTL sweep]
  tmp -- download link --> browser
```

```text
Pages/Login.razor, Pages/Index.razor   login and URL entry / progress / download link
Controllers/                           AuthController, DownloadController
Services/                              AuthService, DownloadProxyService, TempStorageService
k8s/  fly.toml  Dockerfile             deployment
```

## Quick start

```bash
dotnet run                      # local
fly deploy                      # Fly.io
kubectl apply -f k8s/           # Kubernetes
```

The only setting is `AppPassword`. Provide it through the environment or a secret store, never `appsettings.json` (that file is committed and must be treated as public): `fly secrets set AppPassword='...'` on Fly.io, or `APP_PASSWORD` from `k8s/secret.yaml` in Kubernetes. `k8s/ingress-ext-catchall.yaml` is an optional catch-all ingress for hosts not matched by `ingress.yaml`.

## Requirements

.NET 10 SDK; Docker for the container build; a Fly.io account or a Kubernetes cluster to deploy.

## Responsible use

A proxy like this can bypass network restrictions. Use it only where you are allowed to, and respect the origin's terms.

## License

No license file is present in this repository, so all rights are reserved by the owner by default.
