# ClipBridge sync protocol v1

All devices are equal. Devices that share a **group** exchange end-to-end encrypted messages through a
[ntfy](https://ntfy.sh) server (default `https://ntfy.sh`). The server only ever sees ciphertext, the topic name
and traffic metadata.

Notation: `B64` = base64url without padding. `HKDF(ikm, info)` = HKDF-SHA256 with salt `UTF8("ClipBridge/v1")`,
32-byte output. `SEAL(key, plain, aad)` = `0x01 ‖ nonce(12, random) ‖ AES-256-GCM(key, nonce, plain, aad) ‖ tag(16)`.
JSON uses camelCase property names.

## Group

```json
{ "v": 1, "server": "https://ntfy.sh", "root": "<B64 32 random bytes>" }
```

* topic = `"cb1-" + B64(HKDF(root, "ClipBridge/v1/topic")[0..24])` (36 chars)
* encKey = `HKDF(root, "ClipBridge/v1/enc")`

Every device generates a group of its own on first start, so a device is always in exactly one group.

## Device

* `id`: B64 of 16 random bytes, fixed per installation.
* `name`: 1–40 characters, no control characters.
* `pub`: static P-256 ECDH public key, B64 of X.509 SubjectPublicKeyInfo (91 bytes → 122 chars). Used only for key rotation.

## Messages on the group topic

When the device has an access token for the server (settings → advanced), every request to that server carries
`Authorization: Bearer <token>`, so a server with `auth-default-access: deny-all` refuses everyone else. The token is
per device and is not sent to other devices.

Every ntfy message on the group topic has a message text of `B64(SEAL(encKey, JSON, "ClipBridge/v1/msg"))`.
Messages that do not decrypt are ignored.

| type | fields |
|------|--------|
| `hello` | `from`, `name`, `platform` (`windows`/`android`), `pub`, `time`, optional `ask: true` (others answer with their own `hello`) |
| `bye` | `from`, `name`, `time` (the app is closing: show it as offline) |
| `leave` | `from`, `name`, `time` |
| `clip` | `id` (UUID), `from`, `name`, `time`, `mime` (`text/plain`/`image/png`/`image/jpeg`, or any type for a file), `size`, `sha` (B64 SHA-256 of the raw data), `text` (inline UTF-8 text) **or** `blob: true`, optional `file` (file name: the clip is a file, saved to Downloads/ClipBridge instead of the clipboard), optional `ask: true`, optional `to` (list of device ids: only those devices take the clip) |
| `part` | `id` (the file's clip id), `from`, `time`, `part` (0-based index), `parts` (count); attachment is one part of a large file |
| `rotate` | `from`, `time`, `eph` (B64 SPKI of an ephemeral P-256 key), `keys` (map device id → `B64(SEAL(HKDF(ECDH(eph, devicePub), "ClipBridge/v1/rotate"), newRoot, "ClipBridge/v1/rotate:" + deviceId))`), `removed` (device ids) |

`time` is Unix milliseconds. Text up to 2048 UTF-8 bytes is sent inline. Larger text and images are sent as an
ntfy attachment (HTTP `PUT` with `Filename: clip.bin` and the encrypted message in the `Message` header). The
attachment body is `SEAL(encKey, raw, "ClipBridge/v1/blob:" + id)`. Receivers check `size` and `sha`.
Maximum raw size is 14 MiB (ntfy.sh limits attachments to 15 MB).

Large files (over 14 MiB, at most 500 MiB) are sent only when the group's server is not `https://ntfy.sh`. The file
is split into parts of 8 MiB (8388608 bytes; the last part holds the rest). Each part is published as a `part`
message whose attachment is `SEAL(encKey, chunk, "ClipBridge/v1/part:" + id + ":" + index)`. After the last part,
a `clip` message announces the file: `id`, `from`, `name`, `time`, `mime`, `size`, `sha` (of the whole file), `file`
and `parts` = ceil(size / 8 MiB), with neither `text` nor an attachment. The receiver reads the topic's last 12 hours
(`?poll=1&since=12h`), takes the `part` messages with the same `id`, `from` and `parts`, downloads them in order,
checks each part's size, and checks `size` and `sha` of the whole. Parts are written to a temporary file, never held
whole in memory. Older versions ignore `part` messages and a `clip` with `parts` that they cannot read.
A device does not deliver back a large file whose `sha` equals one it sent in the last 10 minutes.

A `clip` with `to` is meant only for the listed devices: every other device ignores it before downloading anything
(attachment or parts). Without `to` a clip is for every device. Versions before 1.1.0 do not know `to` and take every clip.

Receivers ignore their own messages and remember the last ntfy message id to resume with `?since=<id>`.
A device also ignores, for 10 minutes, a clip whose content equals one it sent itself (another device copied it and
sent it back), and does not send content it received in the last 10 minutes when it shows up on its own clipboard.
File names are cleaned the same way on every platform (no folders, no `<>:"/\|?*` or control characters, at most
120 characters); a receiver refuses a name that cleaning would change.

`rotate` replaces `root` (same server) for every device listed in `keys`; devices in `removed` cannot decrypt it.

## Pairing (joining another device's group)

1. The inviting device shows a 4-character code from the Crockford alphabet `0123456789ABCDEFGHJKMNPQRSTVWXYZ`
   (`O`→`0`, `I`/`L`→`1` when typed), valid for 10 minutes.
2. `p = PBKDF2-HMAC-SHA256(code, "ClipBridge/v1/pair", 100000 iterations, 64 bytes)`;
   pair topic = `"cb1p-" + B64(p[0..18])`, pairKey = `p[32..64]`.
   Pair messages are `B64(SEAL(pairKey, JSON, "ClipBridge/v1/pair"))`.
3. Joiner → `{type:"join", nonce, from, name, platform, pub}` with an ephemeral P-256 key.
4. Inviter → `{type:"offer", nonce, pub}` with its own ephemeral key.
   Both compute `s = ECDH`, show `sas = (uint32 big-endian of HKDF(s, "ClipBridge/v1/sas")[0..4]) mod 10000`
   as 4 digits, and the user compares them.
5. User approves on the inviter → `{type:"welcome", nonce, box: B64(SEAL(HKDF(s, "ClipBridge/v1/wrap"), GroupJSON, "ClipBridge/v1/welcome"))}`.
   Declining sends `{type:"reject", nonce}`.
6. The joiner adopts the group, sends `leave` to its old group and `hello` to the new one.

Both devices read the pair topic in two ways at once until pairing ends: a live stream (`/json?since=…`) and a short
request every 6 seconds (`/json?poll=1&since=…`, first one after 2 seconds), so an answer still arrives on networks
that keep a long-lived stream open without passing anything through (seen on mobile data). Both reads ask for
everything since pairing began plus one minute, as a duration (`since=<seconds>s`, counted on a timer, not the clock),
so a reconnect never skips an answer; every ntfy message id is handled once.

An attacker who guesses the code still cannot join without the user approving on the inviting device, and a
man-in-the-middle produces different confirmation numbers on the two screens.
