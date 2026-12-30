# Постоянный релей LockHunter (навсегда)

Релей можно поднять **навсегда** тремя способами. В exe десктопа вшит временный
адрес отладочной среды (Cloudflare quick-tunnel) — он заменяется своим в поле
«URL релея» (вкладка «Телефон и релей»), пересборка не нужна.

Проверка любого релея: `GET <url>/health` → `{"status":"ok","product":"LockHunter Relay",...}`.

## Вариант 1 — домашний ПК + Tailscale Funnel (рекомендуется, бесплатно)

Постоянный публичный HTTPS-адрес без покупки домена и без проброса портов.

1. На всегда-включённом ПК: распаковать `LockHunter.Relay-win-x64.zip` из релиза,
   запустить `START-RELAY.bat` (слушает `0.0.0.0:8080`).
2. Установить [Tailscale](https://tailscale.com/download), войти своим аккаунтом.
3. В PowerShell от администратора:
   ```powershell
   tailscale funnel --bg 8080
   ```
   Tailscale покажет постоянный адрес вида `https://ваш-пк.tailXXXX.ts.net`.
4. Этот адрес — в поле «URL релея» в десктопе и в приложении телефона. Готово.
5. Автозапуск: `START-RELAY.bat` → в `shell:startup` (или задача в Планировщике).
   Tailscale работает службой и стартует с Windows сам.

Минусы: ПК должен быть включён; funnel-адрес публичен (но сам по себе без pairing-секретов
и отпечатка бесполезен — конверты зашифрованы секретом пары).

## Вариант 2 — VPS + Docker

На любом VPS с Docker (~от 400 ₽/мес):

```bash
git clone https://github.com/GrapeGG-developer/LockHunter.git
cd LockHunter
docker compose up -d          # релей на :8080
curl http://localhost:8080/health
```

Перед релеем поставьте Caddy/nginx с HTTPS на ваш домен, проксируя на `localhost:8080`
(SignalR требует WebSocket — Caddy проксирует их из коробки). В приложение — `https://ваш-домен`.

## Вариант 3 — Cloudflare Named Tunnel + свой домен

Для тех, у кого уже есть домен в Cloudflare:

```powershell
cloudflared tunnel login
cloudflared tunnel create lockhunter-relay
cloudflared tunnel route dns lockhunter-relay relay.ваш-домен.com
# config.yml: ingress hostname relay.ваш-домен.com -> service http://localhost:8080
cloudflared.exe service install
```

Быстрый (quick) туннель вида `*.trycloudflare.com` — **не постоянный**: адрес случайный
и живёт только пока запущен процесс cloudflared. Именно такой временно поднят в среде
разработки; для продакшна нужен named tunnel или варианты 1/2 выше.

## Что переживает что

| Событие | Временный (quick-tunnel в песочнице) | Постоянный (вариант 1/2/3) |
|---|---|---|
| Закрытие этой среды разработки | умирает | не зависит |
| Перезагрузка домашнего ПК | — | оживает сам (автозагрузка) |
| Смена адреса | каждый запуск новый | адрес фиксирован |
| Потеря pairing при рестарте релея | да (in-memory) | да — ПК перепривяжется при подключении; секреты пар хранятся на ПК/телефоне |
