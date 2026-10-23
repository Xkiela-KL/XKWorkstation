# XKWorkstation als App (PWA)

XKWorkstation lässt sich als Progressive Web App installieren: eigenes Fenster bzw. Vollbild ohne Browserleiste,
Icon auf dem Home-Bildschirm/Startmenü, App-Verknüpfungen zu *Dashboard* und *Projects*. Die App bleibt eine reine
Online-App – sie steuert einen PC und braucht dafür den Server. Ohne Verbindung erscheint eine eigene Offline-Seite.

## Installieren

| Plattform | So geht's |
| --- | --- |
| **Chrome/Edge (Windows, macOS, Linux)** | `https://workplace.xkiela.dev` öffnen → Banner *Installieren* bzw. Download-Symbol in der Topbar (oder auf der Login-Seite *App installieren*). Alternativ das Installieren-Symbol rechts in der Adressleiste. |
| **Android (Chrome, Edge, Samsung Internet)** | Seite öffnen → Banner *Installieren* oder Menü ⋮ → *App installieren* / *Zum Startbildschirm hinzufügen*. |
| **iPhone/iPad (Safari)** | Seite in Safari öffnen → Teilen-Symbol → *Zum Home-Bildschirm*. Die App zeigt dazu einen Hinweis. Danach **in der App einmal anmelden** – die Home-Bildschirm-App hat auf iOS einen eigenen Cookie-Speicher. |

Installieren geht schon auf der Login-Seite. Das Banner lässt sich wegklicken und meldet sich dann 30 Tage nicht
(`localStorage` `xk-pwa-install-dismissed`); der Button in der Topbar bzw. auf der Login-Seite bleibt.

Über `http://<pi-lan-ip>:5000` (ohne HTTPS) ist kein Service Worker möglich: Die Seite funktioniert normal, ist dort
aber nicht installierbar.

## Bestandteile

| Datei | Zweck |
| --- | --- |
| `wwwroot/manifest.webmanifest` | Name, `start_url`/`scope` `/`, `display: standalone`, Farben `#070a12`, Icons (`any` + `maskable`), Shortcuts `/` und `/projects`. |
| `Pwa/PwaEndpoints.cs` | Liefert `/service-worker.js` aus (anonym, `text/javascript`, `Cache-Control: no-cache, no-store`), setzt `VERSION` und `PRECACHE` vor die Worker-Logik. |
| `Pwa/service-worker.js` | Worker-Logik, als Embedded Resource kompiliert (nicht in `wwwroot`, damit sie nie fingerprinted/immutable ausgeliefert wird). |
| `wwwroot/offline.html` | Offline-Seite im XKWorkstation-Look, lädt bei `online` automatisch neu. |
| `wwwroot/js/pwa.js` | SW-Registrierung, Installieren-Banner/-Button (`beforeinstallprompt`), iOS-Hinweis, Update-Hinweis, Selbstheilung. |
| `wwwroot/css/pwa.css` | Banner, Install-Button-Sichtbarkeit, Safe Areas (Notch), Feinschliff für `display-mode: standalone`. |
| `wwwroot/icons/*`, `wwwroot/favicon.png` | Erzeugt mit `python tools/generate_icons.py` (Pillow): Blitz der Topbar-Marke auf dem Indigo→Cyan-Verlauf. |
| `Components/App.razor` | Manifest-Link, `theme-color`, `viewport-fit=cover`, `apple-mobile-web-app-*`, `apple-touch-icon`, Skripte. |

## Cache-Strategie

XKWorkstation hat Anmeldung und steuert Hardware. Deshalb liegt **nur Statisches** im Cache:

| Anfrage | Verhalten |
| --- | --- |
| Shell-Dateien (`app.css`, `pwa.css`, `pwa.js`, Bootstrap, Blazor-Skripte, Scoped CSS, Icons, `offline.html`, Manifest) | Beim Installieren des Workers vorab in `xk-static-<VERSION>`, danach cache-first. Die CSS/JS-Dateien kommen in ihrer fingerprinted Variante (`app.v1r7558z1b.css`), können also nie veralten. |
| Andere statische Dateien desselben Origins (`.css`, `.js`, `.png`, `.svg`, `.woff2` …) | Cache-first, beim ersten Abruf in `xk-runtime-<VERSION>`. Nur `200`, nur same-origin, nie HTML. |
| Seitennavigationen | Immer vom Netz, **nie gecacht**. Netzfehler oder `502/503/504/52x/530` (Pi bzw. Cloudflare-Tunnel weg) → `offline.html`. |
| `/_blazor` (SignalR), `/api/…`, `/login`, `/logout`, `/konto`, `/access-denied`, `/account`, `/identity`, `/cdn-cgi/…`, `/service-worker.js` | Werden vom Worker gar nicht angefasst. |
| Alles außer `GET` (Login-/Logout-/Antiforgery-Formulare) und fremde Origins (Google Fonts, Bootstrap Icons) | Werden nicht angefasst. |
| Blazor-Enhanced-Navigation (`Accept: blazor-enhanced-nav`) | Wird nicht angefasst. |

Redirects (z. B. `/` → `/login?ReturnUrl=…`) und `Set-Cookie` laufen dadurch direkt über den Browser. Gecachte
Antworten werden ohne `Set-Cookie`/`Content-Encoding` gespeichert.

## Updates

- `VERSION` ist ein Hash über die Precache-Liste, die Worker-Logik und die Build-ID. Jedes Deployment ändert also
  die Bytes von `/service-worker.js`; registriert wird mit `updateViaCache: "none"`, und der Server sendet
  `no-cache, no-store` – weder Browser noch Cloudflare halten eine alte Version fest.
- Der Browser prüft bei jedem Seitenaufruf und die App zusätzlich beim Zurückkehren in den Vordergrund (höchstens alle
  30 min). Eine neue Version installiert sich im Hintergrund, dann erscheint **„Neue Version verfügbar – Neu laden“**.
  Ohne Klick wird sie beim nächsten App-Start aktiv. Alte `xk-*`-Caches löscht die Aktivierung.
- Seiten kommen ohnehin immer frisch vom Server, ein Update betrifft also nur Worker, Offline-Seite und Icons.
- Selbstheilung: Lädt eine Seite ohne CSS (Marker `--xk-css` aus `pwa.css` fehlt), meldet `pwa.js` den Worker ab,
  löscht die `xk-*`-Caches und lädt einmal neu.

## Reverse Proxy

Produktiv läuft die App unter `https://workplace.xkiela.dev` direkt an der Wurzel (Cloudflare Tunnel → Kestrel auf dem
Pi, kein `PathBase`). `start_url`, `scope`, `id` (`/`) und der Worker unter `/service-worker.js` passen dazu.
Sollte die App einmal unter einem Unterpfad laufen, müssen Manifest-URLs, `scope` und die Registrierung in `pwa.js`
mitwandern. HTTPS kommt vom Tunnel; `UseForwardedHeaders` sorgt dafür, dass Cookies dort `Secure` sind.

## Prüfen & Fehlersuche

```bash
curl -sI https://workplace.xkiela.dev/manifest.webmanifest
```

```bash
curl -sI https://workplace.xkiela.dev/service-worker.js
```

Erwartet: `200`, `application/manifest+json` bzw. `text/javascript; charset=utf-8` mit `cache-control: no-cache, no-store, must-revalidate`.

- DevTools → *Anwendung* → *Manifest*: keine Fehler, Icons sichtbar; *Service Worker*: `service-worker.js` aktiv,
  Bereich `/`; *Cache-Speicher*: nur `xk-static-…`/`xk-runtime-…` mit CSS/JS/PNG und `offline.html`.
- Worker zurücksetzen: DevTools → *Service Worker* → *Registrierung aufheben* und *Websitedaten löschen*.
- Lokal (`dotnet run`, `http://localhost:5065`) ist der Worker ebenfalls aktiv – localhost gilt als sicherer Kontext.

## Getestet

Mit Playwright und Edge (Chromium) lokal und gegen `https://workplace.xkiela.dev` in 360×800, 390×844 (iPhone),
412×915 (Android) und 768×1024 (Tablet): alle Seiten ohne horizontales Scrollen, Banner verdeckt nach dem Scrollen
keine Bedienelemente, Safe-Area-Abstände mit emulierter iPhone-Notch, Login/Logout bei aktivem Worker, Offline-Seite.
Screenshots: `docs/pwa-screenshots/`.

Offen bzw. nur auf echten Geräten prüfbar: die Installation selbst (Android-Installationsdialog, iOS *Zum
Home-Bildschirm*), die echte Statusleiste unter iOS und `display-mode: standalone` (lässt sich in Chromium nicht
emulieren).
