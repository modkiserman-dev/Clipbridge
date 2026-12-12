# ClipBridge 전용 중계 서버 (Fly.io)

ntfy.sh 대신 쓸 개인 ntfy 서버입니다. 앱 이름은 `clipbridge-relay-f15a`, 주소는 `https://clipbridge-relay-f15a.fly.dev`, 지역은 도쿄(`nrt`)입니다.

## 처음 배포

flyctl이 설치되어 있고 `fly auth login`이 끝난 PC에서, 이 폴더(`server/fly`)로 이동해 차례로 실행합니다.

```
fly apps create clipbridge-relay-f15a
fly volumes create ntfy_data --region nrt --size 1 -a clipbridge-relay-f15a
fly deploy
```

- 첫 줄에서 이름이 이미 쓰이고 있다고 나오면, 다른 이름으로 바꾸고 `fly.toml`의 `app`과 `server.yml`의 `base-url` 두 곳도 같은 이름으로 고칩니다.
- 볼륨을 만들 때 하나뿐이라 데이터가 보호되지 않는다는 경고가 나오면 `y`로 진행합니다. 여기 저장되는 건 12시간이 지나면 지워지는 암호문뿐입니다.

확인:

```
curl https://clipbridge-relay-f15a.fly.dev/v1/health
```

`{"healthy":true,...}`가 나오면 성공입니다.

## 앱에서 서버 바꾸기

서버를 바꾸면 그 기기는 지금 그룹에서 빠지므로, 기기들을 새 서버에서 다시 연결해야 합니다.

1. 모든 기기에서 **설정 → 고급 → 서버 주소**에 `https://clipbridge-relay-f15a.fly.dev`를 넣고 저장합니다.
2. 한 기기에서 **기기 추가**로 코드를 띄우고, 나머지 기기에서 그 코드를 입력해 다시 연결합니다. (Android의 코드 입력 화면에도 **고급: 중계 서버 주소**가 있으니 같은 주소인지 확인합니다.)

## 설정 요약 (`server.yml`)

| 항목 | 값 | ntfy.sh |
|---|---|---|
| 첨부 한 개 최대 | 20M (앱은 14 MiB까지 보냄) | 15M |
| 첨부 보관 | 12시간 | 3시간 |
| 메시지 보관 | 12시간 | 12시간 |
| 첨부 전체 저장량 | 800M (볼륨 1GB) | — |
| 기기(IP)당 첨부 전송량 | 하루 2G | 하루 500M |

설정을 바꾼 뒤에는 이 폴더에서 `fly deploy`를 다시 실행합니다.

## 주의

이 서버는 로그인 없이 누구나 쓸 수 있습니다. 내용은 기기에서 암호화되지만, 주소를 아는 다른 사람이 서버를 쓰면 트래픽이 늘 수 있습니다. 앱에 접근 토큰 기능을 넣으면 막을 수 있습니다(아직 없음).
