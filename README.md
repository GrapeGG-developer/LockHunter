<p align="center">
  <img src="src/LockHunter.Desktop/Assets/logo.png" width="420" alt="LockHunter">
</p>

# LockHunter

## Что нового в v1.1.0.0 (четырёхразрядная версия: старшие разряды — крупность обновы: v2.0.0.0 мажор, v1.1.0.0 минор, v1.0.1.0 патч, v1.0.0.1 сборка)

- **Встроенный localhost-релей**: SignalR-хаб живёт внутри самого LockHunter (порт 8080). Телефон в той же Wi-Fi сети — и всё, внешние сервера/Tailscale не нужны. Строка привязки теперь содержит адрес релея.
- **Новая иконка** (флешка + светящийся замок) и прозрачный логотип без белого фона.
- **Цветной орнаментальный UI**: градиентный сайдбар с фиолетово-циановым свечением, градиентные кнопки.
- **Анимации**: кнопки «подпрыгивают» при наведении (BounceEase), панели выезжают при смене вкладки, логотип на заставке мягко пульсирует.
- Фикс SxS: сборка папкой на Windows CI + самоэлевация вместо манифеста.


**Маленькая Windows-утилита блокировки компьютера физическим USB-ключом** —
современный наследник USB Raptor. Пока прошитая флешка вставлена, можно работать.
Вынули ключ — экран мгновенно закрывает экранная заставка (собственная, настраиваемая).
Телефон рядом? Аварийная разблокировка подтверждается отпечатком пальца.

- Флешка прошивается одной кнопкой: носитель целиком форматируется в фирменную ФС **LHFS**
  (raw I/O, каталог, журнал транзакций), ключ `LOCK.HUNTER` подписан постквантовой
  подписью **ML-DSA-87** (NIST FIPS 204) и зашифрован фирменным 512-битным шифром
  **LockHunterStream** (⚠️ самописный, не аудирован — см. [docs/CIPHER.md](docs/CIPHER.md)).
- Трей, автозапуск, grace-период при вытаскивании (по умолчанию 2 с), auto-boot lock.
- Заставка: 6 встроенных тем + редактор своих (свой фон/градиент/картинка/логотип, тексты, часы).
- Аварийный канал: ПК ↔ телефон через self-host релей (SignalR); конверты шифруются
  секретом пары, телефон отвечает только после **отпечатка пальца**. Fallback — аварийный PIN.
- Дизайн: Tactical HUD (тёмный минимализм, янтарно-циановые акценты).

## Статус

| Компонент | Состояние |
|---|---|
| Core (крипто, .hunter, LHFS, протокол) | ✅ 22 теста зелёных |
| CLI (прошивка/проверка образа) | ✅ работает |
| Relay (SignalR, Docker) | ✅ собирается и отвечает на smoke-тесте |
| Desktop (WinForms/WPF трей, прошивка, оверлей) | ✅ собирается; ⚠️ нужна проверка на реальной Windows |
| Mobile (MAUI Android, отпечаток) | ⚠️ код написан; нужна сборка с MAUI-workload и устройство |

Подробно: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) · [docs/ROADMAP.md](docs/ROADMAP.md) · [docs/CIPHER.md](docs/CIPHER.md)

## Быстрый старт

### Ядро и CLI (любая ОС, нужен .NET SDK 9)

```bash
dotnet test LockHunter.sln -c Release
dotnet run --project src/LockHunter.Cli -c Release -- provision --image key.img --size-mb 64 --key-out master.key
dotnet run --project src/LockHunter.Cli -c Release -- verify    --image key.img
dotnet run --project src/LockHunter.Cli -c Release -- inspect   --image key.img
```

`provision` создаёт образ носителя: LHFS + `LOCK.HUNTER` (подпись ML-DSA-87, ~18 КБ).
`--key-out` сохраняет мастер-ключ для `decrypt-check` и бэкапа — это секрет, храните офлайн.

### Релей (свой сервер аварийной разблокировки)

```bash
docker compose up -d            # или: dotnet run --project src/LockHunter.Relay
curl http://localhost:8080/health
```

### Десктоп (Windows)

```powershell
dotnet build src\LockHunter.Desktop\LockHunter.Desktop.csproj -c Release
# публикация одного exe-набора:
powershell -File scripts\publish.ps1
```

Приложение запускается от администратора (манифест) — это нужно для raw-доступа к тому флешки.
Вкладка «Прошивка флешки» → выбрать носитель → одна кнопка. Windows может предлагать
форматировать прошитую флешку — нажимайте «Отмена»: её читает только LockHunter.

### Мобильное приложение (Android)

```bash
dotnet workload install maui-android
dotnet build src/LockHunter.Mobile/LockHunter.Mobile.csproj -f net9.0-android -c Release
```

## Как это работает (коротко)

1. **Прошивка** — носитель становится LHFS-томом с GUID; `LOCK.HUNTER` содержит
   512-битный мастер-ключ (в зашифрованном payload) и подпись ML-DSA-87.
   ПК запоминает Volume GUID и fingerprint публичного ключа.
2. **Вотчер** каждую секунду проверяет съёмные носители. Нет ключа → grace → заставка.
3. **Разблокировка** — вставили ключ (подпись + fingerprint сошлись) или телефон
   подтвердил отпечаток в ответ на challenge релея, или ввели аварийный PIN.

## Честные ограничения

- Оверлей блокировки — не Secure Desktop Windows: это защита уровня USB Raptor,
  а не замена BitLocker/блокировки сессии. См. «Модель доверия» в ARCHITECTURE.md.
- LockHunterStream — самописный шифр без аудита. Подлинность ключа держится на
  стандартном ML-DSA-87; шифрование payload — фирменный слой. Не храните этим
  шифром единственную копию чего-то критичного.
- Побитовая копия флешки работает как оригинал (анти-клон — в roadmap).

## Структура репозитория

```
src/LockHunter.Core      net9.0 — крипто, .hunter, LHFS, протокол релея, темы
src/LockHunter.Desktop   net9.0-windows WPF — трей/вотчер/оверлей/прошивка одной кнопкой
src/LockHunter.Relay     net9.0 ASP.NET Core SignalR — self-host релей (+Dockerfile)
src/LockHunter.Mobile    net9.0-android MAUI — привязка, отпечаток, ответ релею
src/LockHunter.Cli       net9.0 — прошивка/проверка/бенчмарк из консоли
tests/LockHunter.Tests   xUnit
installer/               Inno Setup
scripts/                 publish-скрипты (Windows)
docs/                    CIPHER / ARCHITECTURE / ROADMAP
```

Лицензия: MIT (см. LICENSE).
