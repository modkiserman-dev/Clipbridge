<p align="center"><img src="docs/icon.png" width="96" alt=""></p>

# ClipBridge

PC, 폰, 태블릿 사이에서 클립보드(텍스트·스크린샷)를 주고받는 앱입니다.
태블릿에서 찍은 스크린샷을 공유 → **ClipBridge로 보내기**를 누르면, PC에서 바로 **Ctrl+V**로 붙여넣을 수 있습니다.

- **기기끼리 동등하게 연결** — PC가 없어도 폰↔태블릿끼리 연결됩니다.
- **4자리 코드로 연결** — 카메라가 없어도 됩니다. 새 기기는 기존 기기에서 확인 숫자를 보고 ‘허용’해야 들어옵니다.
- **종단간 암호화** — 기기에서 AES-256-GCM으로 암호화한 뒤 중계 서버(기본값 [ntfy.sh](https://ntfy.sh))를 거칩니다. 서버는 내용을 볼 수 없습니다.
- **클립보드 기록** — 텍스트와 이미지를 각각 최근 0~50개(설정에서 조절)까지 보관하고, 누르면 바로 다시 복사됩니다. 핀으로 고정한 항목은 지워지지 않습니다.
- **자동 업데이트 알림** — 새 버전이 GitHub Releases에 올라오면 앱에서 알려 줍니다. Windows 앱은 버튼 하나로 업데이트됩니다.

## 설치

[최신 릴리스](https://github.com/modkiserman-dev/Clipbridge/releases/latest)에서 내려받습니다.

| 기기 | 파일 | 설명 |
|---|---|---|
| Windows 10/11 (64비트) | `ClipBridge.exe` | 설치 없이 파일 하나로 실행됩니다. 원하는 폴더에 두고 실행하세요. |
| Android 9 이상 | `ClipBridge.apk` | 내려받아 열면 설치됩니다. ‘출처를 알 수 없는 앱’ 허용이 필요할 수 있습니다. |

> 처음 실행할 때 Windows SmartScreen 경고가 나올 수 있습니다(코드 서명 인증서가 없는 개인 배포). **추가 정보 → 실행**을 누르면 됩니다.

## 사용법

1. 한 기기에서 **설정 → 기기 추가**를 누르면 4자리 코드가 나옵니다(10분 유효).
2. 연결할 기기에서 **코드 입력**(PC는 **다른 기기의 코드 입력**)에 그 코드를 넣습니다.
3. 두 화면에 같은 확인 숫자가 보이면, 첫 기기에서 **허용**을 누릅니다.
4. 이후에는
   - Windows: 복사하면(스크린샷 포함) 바로 연결된 기기로 갑니다.
   - Android: **설정 → 새 스크린샷 자동 보내기**를 켜면 스크린샷이 찍히는 즉시 갑니다. 복사한 텍스트·이미지는 ClipBridge를 열거나, 알림의 **클립보드 보내기**, 글자 선택 메뉴의 **ClipBridge로 보내기**, 공유 메뉴로 보냅니다. (Android 10부터 백그라운드 앱은 클립보드를 읽을 수 없어서입니다.)
   - 받은 항목은 자동으로 클립보드에 들어갑니다. 지난 항목은 **클립보드 기록**에서 다시 꺼내 쓰거나 다시 보낼 수 있습니다.

화면 모드(시스템 설정 따르기·밝게·어둡게)는 설정에서 바꿉니다.

## 제한

- 한 항목 최대 14 MiB. 이미지는 PNG나 JPEG를 원본 그대로 주고받습니다(다시 압축하지 않음).
- 무료 ntfy.sh 서버는 첨부 파일을 3시간 보관하고, 방문자당 총량 제한이 있습니다([ntfy 문서](https://docs.ntfy.sh/publish/)). 많이 쓰면 설정에서 직접 운영하는 ntfy 서버 주소로 바꿀 수 있습니다.
- 12시간 넘게 꺼져 있던 기기는 그 사이 기기 제거(키 교체)를 놓칠 수 있어, 그때는 다시 연결해야 합니다.

## 개발

```
windows/ClipBridge   .NET 10 WinForms (단일 exe)
android/             Kotlin + Jetpack Compose
docs/PROTOCOL.md     두 앱이 공유하는 동기화·암호화 프로토콜
```

- Windows: `dotnet publish windows/ClipBridge/ClipBridge.csproj -c Release -o out` → `out/ClipBridge.exe --self-test result.txt`
- Android: `cd android && gradle testDebugUnitTest assembleDebug`
- 릴리스: `main`의 `VERSION` 파일 숫자를 올리면(예: `1.0.1`) GitHub Actions가 exe와 서명된 APK를 빌드해 `v1.0.1` 태그와 릴리스를 만듭니다. `v1.2.3` 형식의 태그를 직접 푸시해도 됩니다.
  APK 서명에는 리포 Secrets의 `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD`가 필요합니다.

## 라이선스

MIT.
