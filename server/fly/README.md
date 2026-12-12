# ClipBridge 전용 중계 서버 (Fly.io)

ntfy.sh 대신 쓸 개인 ntfy 서버입니다. 앱 이름은 `clipbridge-relay-f15a`, 주소는 `https://clipbridge-relay-f15a.fly.dev`, 지역은 도쿄(`nrt`)입니다.

## 처음 배포

flyctl이 설치되어 있고 `fly auth login`이 끝난 PC에서, 이 폴더(`server/fly`)로 이동해 차례로 실행합니다.

```
fly apps create clipbridge-relay-f15a
fly volumes create ntfy_data --region nrt --size 3 -a clipbridge-relay-f15a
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
2. 한 기기에서 **기기 추가**로 코드를 띄우고, 나머지 기기에서 그 코드를 입력해 다시 연결합니다. 코드 입력은 설정에 넣은 서버 주소를 그대로 씁니다.

## 접근 토큰 걸기

토큰을 걸면 토큰이 없는 사람은 이 서버를 쓸 수 없습니다. 순서를 지켜야 연결이 끊기는 시간이 짧습니다.

1. 모든 기기의 ClipBridge를 0.3.3 이상으로 업데이트합니다(토큰 입력 칸이 있는 버전).
2. PC에서 이 폴더(`server/fly`)로 이동해 새 설정을 배포합니다. 이때부터 토큰이 없는 기기는 연결되지 않습니다.

```
fly deploy
```

3. 서버에 ClipBridge용 사용자를 만듭니다. 비밀번호는 쓰지 않으므로 임의로 만들어집니다.

```
fly ssh console -a clipbridge-relay-f15a -C 'sh -c "NTFY_PASSWORD=$(head -c 18 /dev/urandom | base64) ntfy user add --role=admin clipbridge"'
```

4. 접근 토큰을 만듭니다. `token tk_... created`처럼 나오는 `tk_`로 시작하는 글자 전체가 토큰입니다.

```
fly ssh console -a clipbridge-relay-f15a -C "ntfy token add --label=ClipBridge clipbridge"
```

5. 모든 기기의 **설정 → 고급 → 접근 토큰**에 그 토큰을 넣고 **적용**을 누릅니다. 서버 주소는 그대로 두면 되고, 그룹도 그대로라 다시 연결할 필요가 없습니다.

토큰을 잃어버렸으면 4번을 다시 하면 새 토큰이 나옵니다. 만든 토큰 목록은 `fly ssh console -a clipbridge-relay-f15a -C "ntfy token list"`로 봅니다.

## 설정 요약 (`server.yml`)

| 항목 | 값 | ntfy.sh |
|---|---|---|
| 첨부 한 개 최대 | 20M (앱은 14 MiB까지 한 번에, 그보다 큰 파일은 8 MiB 조각으로 보냄) | 15M |
| 파일 한 개 최대 (앱 기준) | 500 MiB | 14 MiB |
| 첨부 보관 | 12시간 | 3시간 |
| 메시지 보관 | 12시간 | 12시간 |
| 첨부 전체 저장량 | 2500M (볼륨 3GB) | — |
| 기기(IP)당 첨부 저장량 | 2G | — |
| 기기(IP)당 첨부 전송량 | 하루 10G | 하루 500M |
| 접근 | 토큰이 있어야 함 | 누구나 |

## 볼륨 늘리기 (500 MB 파일용, 1GB로 만든 경우)

```
fly volumes list -a clipbridge-relay-f15a
fly volumes extend <위에서 나온 ID> -s 3 -a clipbridge-relay-f15a
fly deploy
```

볼륨은 늘릴 수만 있고 줄일 수는 없습니다.

설정을 바꾼 뒤에는 이 폴더에서 `fly deploy`를 다시 실행합니다.

## 주의

토큰이 있어야 메시지를 올리고 읽을 수 있습니다. 첨부 파일 주소는 토큰 없이도 열리지만, 주소가 길고 무작위인 데다 내용은 기기에서 암호화되어 있어 다른 사람이 읽을 수 없습니다.
