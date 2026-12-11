using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XKWorkstation.Services.Push {
	public sealed record PushKeys(string P256dh, string Auth);
	public sealed record PushSubscription(string Endpoint, PushKeys Keys, string? User = null, DateTimeOffset? Created = null, string? Device = null);

	/// <summary>Inhalt einer Benachrichtigung; der Service Worker zeigt sie an (siehe Pwa/service-worker.js).</summary>
	public sealed record PushMessage(string Title, string Body, string? Tag = null, string? Url = null, IReadOnlyList<PushAction>? Actions = null,
		bool RequireInteraction = false, DateTimeOffset? ExpiresAt = null);
	public sealed record PushAction(string Action, string Title, string? Post = null);

	/// <summary>
	/// Web Push ohne Fremdbibliothek: VAPID (RFC 8292, ES256) und Nutzlast-Verschlüsselung aes128gcm (RFC 8291).
	/// Schlüssel und Abonnements liegen in data/push.json. Nur Administratoren können Geräte anmelden.
	/// </summary>
	public sealed class WebPushService {
		private const string Subject = "mailto:admin@workplace.xkiela.dev";
		private readonly string _file;
		private readonly HttpClient _http;
		private readonly ILogger<WebPushService> _logger;
		private readonly object _lock = new();
		private Store _store;
		private readonly ECDsa _vapid;

		private sealed class Store {
			public string? VapidPrivate { get; set; }
			public string? VapidPublic { get; set; }
			public List<PushSubscription> Subscriptions { get; set; } = [];
		}

		public WebPushService(IHostEnvironment env, ILogger<WebPushService> logger, HttpClient? http = null) {
			_file = Path.Combine(env.ContentRootPath, "data", "push.json");
			_logger = logger;
			_http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
			_store = Load(_file);
			_vapid = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			if (_store.VapidPrivate is { } priv && _store.VapidPublic is { } pub) {
				var q = B64.Decode(pub);
				_vapid.ImportParameters(new ECParameters {
					Curve = ECCurve.NamedCurves.nistP256, D = B64.Decode(priv),
					Q = new ECPoint { X = q[1..33], Y = q[33..65] }
				});
			} else {
				var p = _vapid.ExportParameters(true);
				_store.VapidPrivate = B64.Encode(p.D!);
				_store.VapidPublic = B64.Encode(Uncompressed(p.Q));
				Save();
			}
		}

		/// <summary>Öffentlicher VAPID-Schlüssel (applicationServerKey) für pushManager.subscribe.</summary>
		public string PublicKey => _store.VapidPublic!;

		public IReadOnlyList<PushSubscription> Subscriptions {
			get { lock (_lock) return _store.Subscriptions.ToList(); }
		}

		public int CountFor(string user) {
			lock (_lock) return _store.Subscriptions.Count(s => s.User == user);
		}

		public void Subscribe(PushSubscription s) {
			if (!Uri.TryCreate(s.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "https")
				throw new ArgumentException("Ungültiger Endpunkt.");
			if (B64.Decode(s.Keys.P256dh).Length != 65 || B64.Decode(s.Keys.Auth).Length != 16)
				throw new ArgumentException("Ungültige Schlüssel.");
			lock (_lock) {
				_store.Subscriptions.RemoveAll(x => x.Endpoint == s.Endpoint);
				_store.Subscriptions.Add(s with { Created = DateTimeOffset.UtcNow });
				Save();
			}
		}

		public bool Unsubscribe(string endpoint) {
			lock (_lock) {
				var removed = _store.Subscriptions.RemoveAll(x => x.Endpoint == endpoint) > 0;
				if (removed)
					Save();
				return removed;
			}
		}

		/// <summary>An alle angemeldeten Geräte senden. Abgelaufene Abonnements (404/410) werden entfernt.</summary>
		public async Task<int> SendToAllAsync(PushMessage message, int ttlSeconds = 120) {
			var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web);
			var sent = 0;
			foreach (var s in Subscriptions) {
				try {
					using var request = BuildRequest(s, payload, ttlSeconds);
					using var response = await _http.SendAsync(request);
					if (response.IsSuccessStatusCode)
						sent++;
					else if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) {
						Unsubscribe(s.Endpoint);
						_logger.LogInformation("Push-Abonnement abgelaufen, entfernt ({User})", s.User);
					} else
						_logger.LogWarning("Push fehlgeschlagen: {Status} {Body}", (int)response.StatusCode, await response.Content.ReadAsStringAsync());
				} catch (Exception ex) {
					_logger.LogWarning(ex, "Push fehlgeschlagen");
				}
			}
			return sent;
		}

		public HttpRequestMessage BuildRequest(PushSubscription s, byte[] payload, int ttlSeconds) {
			var endpoint = new Uri(s.Endpoint);
			var request = new HttpRequestMessage(HttpMethod.Post, endpoint) {
				Content = new ByteArrayContent(Encrypt(B64.Decode(s.Keys.P256dh), B64.Decode(s.Keys.Auth), payload))
			};
			request.Content.Headers.ContentType = new("application/octet-stream");
			request.Content.Headers.ContentEncoding.Add("aes128gcm");
			request.Headers.TryAddWithoutValidation("TTL", ttlSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
			request.Headers.TryAddWithoutValidation("Urgency", "high");
			request.Headers.TryAddWithoutValidation("Authorization", $"vapid t={VapidJwt(endpoint)}, k={PublicKey}");
			return request;
		}

		private string VapidJwt(Uri endpoint) {
			var header = B64.Encode("""{"typ":"JWT","alg":"ES256"}"""u8.ToArray());
			var claims = B64.Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> {
				["aud"] = endpoint.GetLeftPart(UriPartial.Authority),
				["exp"] = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds(),
				["sub"] = Subject
			}));
			var unsigned = $"{header}.{claims}";
			byte[] signature;
			lock (_vapid)
				signature = _vapid.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
			return $"{unsigned}.{B64.Encode(signature)}";
		}

		/// <summary>RFC 8291: ein einzelner aes128gcm-Datensatz.</summary>
		public static byte[] Encrypt(byte[] uaPublic, byte[] authSecret, byte[] payload, byte[]? salt = null, ECDiffieHellman? serverKey = null) {
			salt ??= RandomNumberGenerator.GetBytes(16);
			using var server = serverKey ?? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
			var asPublic = Uncompressed(server.ExportParameters(false).Q);
			using var ua = ECDiffieHellman.Create(new ECParameters {
				Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = uaPublic[1..33], Y = uaPublic[33..65] }
			});
			var ecdh = server.DeriveRawSecretAgreement(ua.PublicKey);

			var keyInfo = Concat("WebPush: info\0"u8.ToArray(), uaPublic, asPublic);
			var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdh, 32, authSecret, keyInfo);
			var cek = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
			var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());

			var plain = Concat(payload, [0x02]); // Trennzeichen "letzter Datensatz", ohne Auffüllung
			var cipher = new byte[plain.Length];
			var tag = new byte[16];
			using (var aes = new AesGcm(cek, 16))
				aes.Encrypt(nonce, plain, cipher, tag);

			var header = new byte[16 + 4 + 1 + asPublic.Length];
			salt.CopyTo(header, 0);
			BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), 4096);
			header[20] = (byte)asPublic.Length;
			asPublic.CopyTo(header, 21);
			return Concat(header, cipher, tag);
		}

		private static byte[] Uncompressed(ECPoint q) => Concat([0x04], q.X!, q.Y!);

		private static byte[] Concat(params byte[][] parts) {
			var result = new byte[parts.Sum(p => p.Length)];
			var offset = 0;
			foreach (var p in parts) {
				p.CopyTo(result, offset);
				offset += p.Length;
			}
			return result;
		}

		private void Save() {
			Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
			AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(_store, JsonSerializerOptions.Web));
		}

		private static Store Load(string file) {
			try {
				return File.Exists(file) ? JsonSerializer.Deserialize<Store>(File.ReadAllText(file), JsonSerializerOptions.Web) ?? new() : new();
			} catch (JsonException) {
				return new();
			}
		}
	}

	public static class B64 {
		public static string Encode(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

		public static byte[] Decode(string s) {
			s = s.Replace('-', '+').Replace('_', '/');
			return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
		}
	}
}
