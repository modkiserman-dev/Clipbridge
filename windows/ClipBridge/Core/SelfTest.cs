using System.Drawing.Imaging;
using System.Text;

namespace ClipBridge;

/// <summary>Headless checks run in CI: `ClipBridge.exe --self-test results.txt`. Uses an in-memory relay and temp folders.</summary>
static class SelfTest
{
    public static async Task<int> Run(string output)
    {
        var log = new List<string>();
        void Check(bool value, string name) { if (!value) throw new Exception("FAIL " + name); log.Add("PASS " + name); }
        async Task<bool> Rejects(Func<Task> action) { try { await action(); return false; } catch { return true; } }
        string dir = Path.Combine(Path.GetTempPath(), "clipbridge-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        AppPaths.Root = Path.Combine(dir, "app");
        try
        {
            // Cross-language vectors, identical in android/app/src/test.
            byte[] root = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
            var g = new Group(1, Group.DefaultServer, Crypto.B64(root));
            Check(g.Topic == "cb1-20ctEHSpI4IXDjRd_2uS6aZ69ynA7ylB", "Vector: group topic");
            Check(Crypto.B64(g.EncKey) == "D-gUI4Qg5-43A8hDU5LEk-VyDAcbqXaC9HGGfIl7Npg", "Vector: group encryption key");
            var (pairTopic, pairKey) = PairCode.Derive("K7M2");
            Check(pairTopic == "cb1p-QKyDePaWTi1GsN4BZKhsxUoJ" && Crypto.B64(pairKey) == "Vhng2lEn-N9ME3PQhtgeVTNUKjffELrmMrunsTYoF3o", "Vector: pairing code derivation");
            Check(PairCode.Sas(Enumerable.Repeat((byte)0x11, 32).ToArray()) == "8518", "Vector: confirmation number");
            var hello = Protocol.Decode("AQABAgMEBQYHCAkKC1KykVxDWF20xnfg_rPK3lT9jLoXPv7obOJgvwDNAymuw4BMquxulWoU1i4", g.EncKey, Protocol.MsgAad);
            Check(hello.Type == "hello" && hello.From == "x", "Vector: decrypt message sealed by another implementation");
            Check(PairCode.Normalize("k7m2") == "K7M2" && PairCode.Normalize("O1L-A") == "011A" && PairCode.Normalize("K7M") == null && PairCode.Normalize("K7MU") == null, "Code normalization");

            // Persistence.
            string pathA = Path.Combine(dir, "a.dat");
            string idA;
            using (var first = new DeviceState(pathA)) { idA = first.DeviceId; first.SetName("테스트 PC"); first.SetToken(" tk_test123 "); }
            using var a = new DeviceState(pathA);
            Check(a.DeviceId == idA && a.Name == "테스트 PC", "Device identity survives reload");
            Check(a.Token == "tk_test123" && !Encoding.UTF8.GetString(File.ReadAllBytes(pathA)).Contains("tk_test123"), "Access token is kept, encrypted with the state");
            a.SetToken(null);
            Check(NtfyRelay.CheckToken("  tk_abc  ") == "tk_abc" && NtfyRelay.CheckToken("") == null && await Rejects(() => Task.FromResult(NtfyRelay.CheckToken("tk a\r\nX: y"))), "Access token check refuses spaces and line breaks");
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(pathA)).Contains(a.Group.Root), "State file is DPAPI protected");
            using var b = new DeviceState(Path.Combine(dir, "b.dat"));
            using var c = new DeviceState(Path.Combine(dir, "c.dat"));
            Check(a.Group.Root != b.Group.Root, "Each device starts in its own group");

            var relay = new MemoryRelay();
            Sync.AnswerTimeout = TimeSpan.FromSeconds(1);
            await using var syncA = new Sync(relay, a);
            await using var syncB = new Sync(relay, b, "android");
            await using var syncC = new Sync(relay, c, "android");
            var gotB = new List<(Clip Clip, bool Live)>();
            var gotC = new List<(Clip Clip, bool Live)>();
            var gotA = new List<Clip>();
            syncA.Received += (clip, live) => { lock (gotA) gotA.Add(clip); return Task.CompletedTask; };
            syncB.Received += (clip, live) => { lock (gotB) gotB.Add((clip, live)); return Task.CompletedTask; };
            syncC.Received += (clip, live) => { lock (gotC) gotC.Add((clip, live)); return Task.CompletedTask; };
            syncA.Start(); syncB.Start(); syncC.Start();

            async Task Until(Func<bool> condition, string name)
            {
                for (int i = 0; i < 300 && !condition(); i++) await Task.Delay(20);
                Check(condition(), name);
            }

            // Pairing B and C into A's group.
            await using (var invite = syncA.Invite())
            {
                string? sasA = null, sasB = null;
                invite.Requested += r => { sasA = r.Sas; _ = invite.Approve(r, default); };
                invite.Start();
                await syncB.Join(Group.DefaultServer, PairCode.Display(invite.Code).ToLowerInvariant(), s => sasB = s, default);
                Check(b.Group == a.Group, "Joining device receives the group after approval");
                Check(sasA != null && sasA == sasB, "Both devices show the same confirmation number");
                await syncC.Join(Group.DefaultServer, invite.Code, _ => { }, default);
                Check(c.Group == a.Group, "Second device joins the same group");
            }
            await using (var invite = syncA.Invite())
            {
                invite.Requested += r => { _ = invite.Reject(r, default); };
                invite.Start();
                using var other = new DeviceState(Path.Combine(dir, "d.dat"));
                await using var syncD = new Sync(relay, other);
                Check(await Rejects(() => syncD.Join(Group.DefaultServer, invite.Code, _ => { }, default)) && other.Group != a.Group, "Declined request does not join");
                Check(await Rejects(() => syncD.Join(Group.DefaultServer, "ZZZZ", _ => { }, new CancellationTokenSource(1500).Token)), "Wrong code does not join");
            }
            // Pairing still finishes when the live stream passes nothing through, as on some mobile networks.
            (TimeSpan firstPoll, TimeSpan pollEvery) = (PairWatch.FirstPoll, PairWatch.PollEvery);
            PairWatch.FirstPoll = TimeSpan.FromMilliseconds(100);
            PairWatch.PollEvery = TimeSpan.FromMilliseconds(200);
            try
            {
                var stalled = new StalledStreamRelay(new MemoryRelay());
                using var inviter = new DeviceState(Path.Combine(dir, "e.dat"));
                using var joiner = new DeviceState(Path.Combine(dir, "f.dat"));
                await using var invite = new PairInvite(stalled, inviter);
                invite.Requested += r => { _ = invite.Approve(r, default); };
                invite.Start();
                string? sas = null;
                var joined = await PairJoin.Join(stalled, Group.DefaultServer, invite.Code, joiner, n => sas = n, new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
                Check(joined == inviter.Group && sas != null, "Pairing works when the live stream stalls");
            }
            finally { (PairWatch.FirstPoll, PairWatch.PollEvery) = (firstPoll, pollEvery); }
            await Until(() => a.Members.Count == 2 && b.Members.Any(m => m.Key == a.DeviceId), "Devices learn each other's names");

            // Text and image delivery.
            await syncA.Send("text/plain", Encoding.UTF8.GetBytes("안녕하세요 ClipBridge"));
            await Until(() => gotB.Any(x => x.Clip.AsText() == "안녕하세요 ClipBridge") && gotC.Count == 1, "Text reaches every other device");
            Check(gotB[^1].Live && gotB[^1].Clip.FromName == "테스트 PC", "Fresh clip is marked live with sender name");
            string longText = string.Concat(Enumerable.Repeat("긴 텍스트 ", 2000));
            await syncB.Send("text/plain", Encoding.UTF8.GetBytes(longText));
            await Until(() => gotC.Any(x => x.Clip.AsText() == longText), "Long text travels as encrypted attachment");
            using var bitmap = new Bitmap(64, 40);
            using (var graphics = Graphics.FromImage(bitmap)) graphics.Clear(Color.SteelBlue);
            using var png = new MemoryStream();
            bitmap.Save(png, ImageFormat.Png);
            await syncA.Send("image/png", png.ToArray());
            await Until(() => gotB.Any(x => x.Clip.Mime == "image/png" && x.Clip.Data.SequenceEqual(png.ToArray())), "PNG arrives byte-for-byte");
            Check(await Rejects(() => syncA.Send("image/png", Encoding.UTF8.GetBytes("not a png"))), "Invalid PNG is refused");
            using var jpeg = new MemoryStream();
            bitmap.Save(jpeg, ImageFormat.Jpeg);
            Check(Protocol.JpegSize(jpeg.ToArray()) == (64, 40) && Protocol.ImageMime(jpeg.ToArray()) == "image/jpeg", "JPEG size is read from its header");
            await syncA.Send("image/jpeg", jpeg.ToArray());
            await Until(() => gotB.Any(x => x.Clip.Mime == "image/jpeg" && x.Clip.Data.SequenceEqual(jpeg.ToArray())), "JPEG arrives byte-for-byte");
            Check(await Rejects(() => syncA.Send("image/gif", png.ToArray())), "Other image types are refused");

            // Files (PDF and so on) travel with their name and are saved without overwriting.
            byte[] pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n%테스트 문서\n%%EOF");
            await syncA.Send(FileTransfer.MimeFor("보고서.pdf"), pdf, fileName: "보고서.pdf");
            await Until(() => gotB.Any(x => x.Clip.FileName == "보고서.pdf" && x.Clip.Mime == "application/pdf" && x.Clip.Data.SequenceEqual(pdf)), "File arrives with its name and type");
            string downloads = Path.Combine(dir, "downloads");
            var fileClip = gotB.First(x => x.Clip.IsFile).Clip;
            string savedFirst = FileTransfer.Save(fileClip, downloads), savedSecond = FileTransfer.Save(fileClip, downloads);
            Check(Path.GetFileName(savedFirst) == "보고서.pdf" && Path.GetFileName(savedSecond) == "보고서 (2).pdf" && File.ReadAllBytes(savedSecond).SequenceEqual(pdf), "Received files never overwrite each other");
            Check(Protocol.CleanFileName("..\\..\\Windows\\evil?.exe") == "evil.exe" && Protocol.CleanFileName("...") == "파일", "File names cannot leave the folder");
            Check(await Rejects(() => syncA.Send("application/pdf", pdf, fileName: "a/../b.pdf")), "Unsafe file names are refused");
            Check(await Rejects(() => syncA.Send("application/pdf", new byte[Protocol.MaxData + 1], fileName: "큰 파일.pdf")), "Files over the size limit are refused");

            // A file for chosen devices only: the others skip it without downloading.
            await syncA.Send(FileTransfer.MimeFor("B에게만.pdf"), pdf, fileName: "B에게만.pdf", to: new[] { b.DeviceId });
            await syncA.Send("text/plain", Encoding.UTF8.GetBytes("모두에게"));
            await Until(() => gotB.Any(x => x.Clip.FileName == "B에게만.pdf"), "File for one device reaches that device");
            await Until(() => gotC.Any(x => x.Clip.AsText() == "모두에게"), "Text after it reaches the other device");
            Check(!gotC.Any(x => x.Clip.FileName == "B에게만.pdf"), "Other devices skip a file not meant for them");

            // Received files list: the shell makes a picture for a received file, on the background thread like the list does.
            {
                string picture = Path.Combine(downloads, "미리보기.png");
                using (var sample = new Bitmap(120, 80))
                {
                    using (var paint = Graphics.FromImage(sample)) paint.Clear(Color.SteelBlue);
                    sample.Save(picture, ImageFormat.Png);
                }
                var made = new TaskCompletionSource<Image?>();
                ShellThumbnails.Request(picture, 64, image => made.TrySetResult(image));
                using var thumb = await made.Task.WaitAsync(TimeSpan.FromSeconds(30));
                Check(thumb != null && thumb.Width <= 64 && thumb.Height <= 64, "Received file gets a shell thumbnail");
                FileTransfer.CustomFolder = Path.Combine(dir, "내 폴더");
                Check(FileTransfer.Folder == FileTransfer.CustomFolder && File.Exists(FileTransfer.Save(fileClip)), "Received files go to the folder chosen in the settings");
                FileTransfer.CustomFolder = null;
            }

            // Large files: on a private relay server they travel in parts, straight from and to disk.
            using (var e = new DeviceState(Path.Combine(dir, "e.dat")))
            using (var f = new DeviceState(Path.Combine(dir, "f.dat")))
            {
                e.SetGroup(Group.Create("https://relay.example"), keepMembers: false);
                f.SetGroup(e.Group, keepMembers: false);
                await using var syncE = new Sync(relay, e);
                await using var syncF = new Sync(relay, f, "android");
                var gotF = new List<Clip>();
                syncF.Received += (clip, live) => { lock (gotF) gotF.Add(clip); return Task.CompletedTask; };
                syncE.Start(); syncF.Start();
                byte[] big = System.Security.Cryptography.RandomNumberGenerator.GetBytes(Protocol.PartSize * 2 + 12345);
                string bigPath = Path.Combine(dir, "큰 영상.mp4");
                File.WriteAllBytes(bigPath, big);
                await syncE.SendFile(bigPath, "video/mp4", "큰 영상.mp4", Guid.NewGuid().ToString());
                await Until(() => { lock (gotF) return gotF.Any(x => x.DataPath != null); }, "Large file arrives in parts");
                Clip bigClip;
                lock (gotF) bigClip = gotF.First(x => x.DataPath != null);
                Check(bigClip.FileName == "큰 영상.mp4" && File.ReadAllBytes(bigClip.DataPath!).SequenceEqual(big), "Large file is put together byte-for-byte");
                string savedBig = FileTransfer.Save(bigClip, downloads);
                Check(File.ReadAllBytes(savedBig).SequenceEqual(big) && !File.Exists(bigClip.DataPath!), "Received large file is moved into the downloads folder");
                Check(await Rejects(() => syncA.SendFile(bigPath, "video/mp4", "큰 영상.mp4", Guid.NewGuid().ToString())), "Large files are refused on the public ntfy.sh server");
            }

            // A clip that another device copies and sends back is not delivered again.
            await syncA.Send("text/plain", Encoding.UTF8.GetBytes("되돌아오는 글\r\n"));
            await Until(() => gotB.Any(x => x.Clip.AsText() == "되돌아오는 글\r\n"), "Echo test text arrives");
            Check(syncB.JustReceived("text/plain", Encoding.UTF8.GetBytes("되돌아오는 글\n")), "Receiver recognizes what it just got, even with other line endings");
            int beforeEcho = gotA.Count;
            await syncB.Send("text/plain", Encoding.UTF8.GetBytes("되돌아오는 글\n"));
            await syncB.Send("text/plain", Encoding.UTF8.GetBytes("새 글"));
            await Until(() => gotA.Any(x => x.AsText() == "새 글"), "New text from another device arrives");
            Check(!gotA.Skip(beforeEcho).Any(x => x.AsText().StartsWith("되돌아오는 글")), "Echoed text is not delivered back to its sender");

            // Closing an app tells the others right away.
            await Until(() => syncA.Status == SyncState.Online && syncB.Status == SyncState.Online, "Devices are online");
            Check(syncA.IsOnline(a.Members.First(m => m.Key == b.DeviceId).Value), "Other device shows as online");
            await syncB.SayBye(TimeSpan.FromSeconds(5));
            await Until(() => !syncA.IsOnline(a.Members.First(m => m.Key == b.DeviceId).Value), "Closed device shows as offline at once");
            await Task.Delay(Sync.AnswerTimeout);
            await syncA.Send("text/plain", Encoding.UTF8.GetBytes("거기 있나요"));
            await Until(() => syncA.IsOnline(a.Members.First(m => m.Key == b.DeviceId).Value), "Sending asks offline devices, and an answer shows them online again");
            Check(await Rejects(() => syncA.Send("text/plain", new byte[Protocol.MaxData + 1])), "Oversized clip is refused");

            // Tampered and foreign messages are ignored.
            int before = gotB.Count;
            await relay.Publish(a.Group.Server, a.Group.Topic, "AQ" + new string('A', 60), null, default);
            await relay.Publish(a.Group.Server, a.Group.Topic, Protocol.Encode(new Message { Type = "clip", From = "x" }, Crypto.Random(32), Protocol.MsgAad), null, default);
            await Task.Delay(200);
            Check(gotB.Count == before, "Tampered or foreign messages are ignored");

            // Removing C rotates the key; C no longer receives.
            var oldGroup = a.Group;
            await syncA.Remove(c.DeviceId, default);
            await Until(() => b.Group == a.Group && b.Group != oldGroup, "Remaining device follows key rotation");
            Check(c.Group == oldGroup, "Removed device keeps only the old key");
            int cCount = gotC.Count;
            await syncA.Send("text/plain", Encoding.UTF8.GetBytes("after rotation"));
            await Until(() => gotB.Any(x => x.Clip.AsText() == "after rotation"), "Delivery continues after rotation");
            await Task.Delay(200);
            Check(gotC.Count == cCount, "Removed device cannot read new clips");

            // History.
            var history = new History(Path.Combine(dir, "history"));
            for (int i = 0; i < 60; i++) history.Add(new Clip(Guid.NewGuid().ToString(), "x", "기기", Crypto.Now, "text/plain", Encoding.UTF8.GetBytes("item " + i)));
            Check(history.Items(HistoryKind.Text).Count == History.MaxPerKind && history.Items(HistoryKind.Text)[0].Text == "item 59", "History keeps the latest 50 texts");
            var pinned = history.Items(HistoryKind.Text)[^1];
            history.TogglePin(pinned.Id);
            history.Add(new Clip(Guid.NewGuid().ToString(), "x", "기기", Crypto.Now, "text/plain", Encoding.UTF8.GetBytes("newest")));
            Check(history.Items(HistoryKind.Text).Any(i => i.Id == pinned.Id), "Pinned items are kept");
            history.Add(new Clip(Guid.NewGuid().ToString(), "x", "기기", Crypto.Now, "image/png", png.ToArray()));
            history.Add(new Clip(Guid.NewGuid().ToString(), "x", "기기", Crypto.Now, "image/png", png.ToArray()));
            Check(history.Items(HistoryKind.Image).Count == 1 && File.Exists(history.ImagePath(history.Items(HistoryKind.Image)[0])), "Duplicate images are stored once");
            history.Add(new Clip(Guid.NewGuid().ToString(), "x", "기기", Crypto.Now, "image/jpeg", jpeg.ToArray()));
            Check(History.ImageMime(history.Items(HistoryKind.Image)[0]) == "image/jpeg", "JPEG history items keep their type");
            history.Limit = k => k == HistoryKind.Text ? 5 : 50;
            history.Enforce();
            Check(history.Items(HistoryKind.Text).Count(i => !i.Pinned) == 5 && history.Items(HistoryKind.Text).Any(i => i.Pinned), "Lowered history limit trims old unpinned items");
            history.Limit = _ => History.MaxPerKind;
            var reloaded = new History(Path.Combine(dir, "history"));
            Check(reloaded.Items(HistoryKind.Text).Count == history.Items(HistoryKind.Text).Count, "History survives restart");

            Check(Updater.TryParseTag("v1.2.3", out var v) && v == new Version(1, 2, 3) && !Updater.TryParseTag("v1.3.0-beta", out _), "Release tag parsing");
            log.Add("All checks passed.");
            return 0;
        }
        catch (Exception e) { log.Add(e.ToString()); return 1; }
        finally
        {
            try { File.WriteAllLines(output, log); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

/// <summary>A relay whose live stream opens but never passes anything through, as some mobile networks do.</summary>
sealed class StalledStreamRelay(MemoryRelay inner) : IRelay
{
    public Task Publish(string server, string topic, string message, byte[]? attachment, CancellationToken cancellation) => inner.Publish(server, topic, message, attachment, cancellation);
    public Task Subscribe(string server, string topic, string since, Func<RelayEvent, Task> onEvent, CancellationToken cancellation) => Task.Delay(Timeout.Infinite, cancellation);
    public Task<IReadOnlyList<RelayEvent>> Poll(string server, string topic, string since, CancellationToken cancellation) => inner.Poll(server, topic, since, cancellation);
    public Task<byte[]> Download(string server, string url, long max, CancellationToken cancellation) => inner.Download(server, url, max, cancellation);
}
