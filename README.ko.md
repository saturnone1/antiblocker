# antiblocker

**한국어** · [English](README.md)

> 비밀번호로 보호되는 다운로드 프록시입니다. URL을 주면 서버가 대신 파일을 받아 오고, 사용자는 서버에서 내려받습니다. 클라이언트 PC는 원본에 접근할 수 없지만 서버는 가능한 경우에 유용합니다.

![.NET](https://img.shields.io/badge/.NET-10-512BD4)
![Blazor](https://img.shields.io/badge/UI-Blazor%20Server-5C2D91)
![Deploy](https://img.shields.io/badge/deploy-Fly.io%20%7C%20Kubernetes-2496ED)

## 주요 기능

- **공용 비밀번호 로그인** — 로그인에 성공하면 메모리에 보관되는 세션 토큰을 발급합니다.
- **받기 전 확인** — `HEAD`(거부되면 헤더만 받는 `GET`)로 파일명·크기·콘텐츠 형식을 먼저 보여 줍니다.
- **스트리밍 수신** — `ResponseHeadersRead`로 파일 전체를 버퍼링하지 않습니다.
- **임시 저장** — 무작위 12자 ID, 파일명 정리, TTL 후 만료(30분마다 정리).
- **SSRF 차단** — `localhost`, `127.0.0.0/8`, `0.0.0.0`, RFC1918 대역, 링크 로컬 `169.254.`(클라우드 메타데이터 엔드포인트 포함), IPv6 `::1`·`fc00:`·`fd`를 막고 차단 사유를 로그에 남깁니다.
- **경로 조작 방지** — 저장 파일명에 `Path.GetFileName`과 추가 정리를 적용합니다.

## 구조

```mermaid
flowchart LR
  browser[브라우저] -- 로그인 --> app[Blazor Server<br/>AuthController · Index.razor]
  app --> svc[DownloadProxyService<br/>SSRF 허용 목록 검사]
  svc -- "HEAD / GET" --> origin[(원본 서버)]
  svc --> tmp[TempStorageService<br/>임시 폴더 + TTL 정리]
  tmp -- 다운로드 링크 --> browser
```

```text
Pages/Login.razor, Pages/Index.razor   로그인, URL 입력·진행률·다운로드 링크
Controllers/                           AuthController, DownloadController
Services/                              AuthService, DownloadProxyService, TempStorageService
k8s/  fly.toml  Dockerfile             배포
```

## 빠른 시작

```bash
dotnet run                      # 로컬
fly deploy                      # Fly.io
kubectl apply -f k8s/           # Kubernetes
```

설정은 `AppPassword` 하나입니다. `appsettings.json`은 저장소에 커밋되므로 공개된 값으로 취급하고, 환경 변수나 비밀 저장소로 주입하십시오. Fly.io는 `fly secrets set AppPassword='...'`, Kubernetes는 `k8s/secret.yaml`의 `APP_PASSWORD`를 사용합니다. `k8s/ingress-ext-catchall.yaml`은 `ingress.yaml`에 맞지 않는 호스트에도 응답하게 하는 선택형 인그레스입니다.

## 요구 환경

.NET 10 SDK, 컨테이너 빌드용 Docker, 배포용 Fly.io 계정 또는 Kubernetes 클러스터.

## 책임 있는 사용

이런 프록시는 네트워크 제한을 우회할 수 있습니다. 허용된 범위에서만 사용하고 원본의 이용 약관을 지키십시오.

## 라이선스

저장소에 라이선스 파일이 없어 기본적으로 모든 권리가 소유자에게 있습니다.
