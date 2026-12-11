using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using XKWorkstation.Services.Push;

namespace XKWorkstation.Tests {
	public sealed class WebPushTests : IDisposable {
		private readonly string _dir = Path.Combine(Path.GetTempPath(), "xkws-push-" + Guid.NewGuid().ToString("N"));

		public WebPushTests() => Directory.CreateDirectory(_dir);

		public void Dispose() {
			try { Directory.Delete(_dir, recursive: true); } catch { /* ignorieren */ }
		}

		private sealed class Env(string root) : IHostEnvironment {
			public string EnvironmentName { get; set; } = "Test";
			public string ApplicationName { get; set; } = "t";
			public string ContentRootPath { get; set; } = root;
			public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
		}

		/// <summary>Entschlüsselt wie ein Browser (RFC 8291, Empfängerseite) – unabhängige Gegenprobe zur Verschlüsselung.</summary>
		private static byte[] Decrypt(ECDiffieHellman ua, byte[] uaPublic, byte[] auth, byte[] body) {
			var salt = body[..16];
			Assert.Equal(4096u, BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16)));
			var idLen = body[20];
			var asPublic = body[21..(21 + idLen)];
			var cipher = body[(21 + idLen)..];
			using var server = ECDiffieHellman.Create(new ECParameters {
				Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..65] }
			});
			var ecdh = ua.DeriveRawSecretAgreement(server.PublicKey);
			using var h1 = new HMACSHA256(auth);
			var prkKey = h1.ComputeHash(ecdh);
			using var h2 = new HMACSHA256(prkKey);
			var ikm = h2.ComputeHash([.. "WebPush: info\0"u8.ToArray(), .. uaPublic, .. asPublic, 0x01]);
			using var h3 = new HMACSHA256(salt);
			var prk = h3.ComputeHash(ikm);
			using var h4 = new HMACSHA256(prk);
			var cek = h4.ComputeHash([.. "Content-Encoding: aes128gcm\0"u8.ToArray(), 0x01])[..16];
			var nonce = h4.ComputeHash([.. "Content-Encoding: nonce\0"u8.ToArray(), 0x01])[..12];
			var plain = new byte[cipher.Length - 16];
			using var aes = new AesGcm(cek, 16);
			aes.Decrypt(nonce, cipher[..^16], cipher[^16..], plain);
			Assert.Equal(0x02, plain[^1]);
			return plain[..^1];
		}

		[Fact]
		public void Payload_round_trips_through_rfc8291_encryption() {
			using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
			var q = ua.ExportParameters(false).Q;
			byte[] uaPublic = [0x04, .. q.X!, .. q.Y!];
			var auth = RandomNumberGenerator.GetBytes(16);
			var payload = Encoding.UTF8.GetBytes("""{"title":"Standby in 60 s"}""");

			var body = WebPushService.Encrypt(uaPublic, auth, payload);
			Assert.Equal(payload, Decrypt(ua, uaPublic, auth, body));
		}

		[Fact]
		public void Request_carries_vapid_and_keys_persist() {
			using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
			var q = ua.ExportParameters(false).Q;
			var sub = new PushSubscription("https://fcm.googleapis.com/fcm/send/abc", new PushKeys(B64.Encode([0x04, .. q.X!, .. q.Y!]), B64.Encode(new byte[16])), "admin");
			var push = new WebPushService(new Env(_dir), NullLogger<WebPushService>.Instance);
			push.Subscribe(sub);
			using var request = push.BuildRequest(sub, "x"u8.ToArray(), 60);
			var auth = request.Headers.GetValues("Authorization").Single();
			Assert.StartsWith("vapid t=", auth);
			Assert.EndsWith($", k={push.PublicKey}", auth);
			Assert.Equal("aes128gcm", request.Content!.Headers.ContentEncoding.Single());

			// JWT-Signatur mit dem öffentlichen Schlüssel prüfen.
			var jwt = auth["vapid t=".Length..auth.IndexOf(',')].Split('.');
			var key = B64.Decode(push.PublicKey);
			using var ecdsa = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = key[1..33], Y = key[33..65] } });
			Assert.True(ecdsa.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}"), B64.Decode(jwt[2]), HashAlgorithmName.SHA256));
			Assert.Contains("\"aud\":\"https://fcm.googleapis.com\"", Encoding.UTF8.GetString(B64.Decode(jwt[1])));

			var again = new WebPushService(new Env(_dir), NullLogger<WebPushService>.Instance);
			Assert.Equal(push.PublicKey, again.PublicKey);
			Assert.Single(again.Subscriptions);
		}
	}
}
