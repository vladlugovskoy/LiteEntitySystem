# HealthLiteEntitySystem

Форк LiteEntitySystem для .NET 10 и браузера. Браузерный клиент подключается к выделенному серверу через WebRTC DataChannel. Сервер может обслуживать WebRTC и LiteNetLib в одном ServerEntityManager. Исходная ревизия и результаты испытаний приведены в [PROGRESS.md](PROGRESS.md).

## Подключение из исходников

В проекте приложения замените ссылку на пакет LiteEntitySystem ссылкой на библиотеку. Путь задаётся относительно проекта приложения.

```xml
<ItemGroup>
  <ProjectReference Include="../LiteEntitySystem/LiteEntitySystem.csproj" />
</ItemGroup>
```

Проект на `net10.0` использует сборку библиотеки для `net8.0`. Имя сборки и пространство имён — `LiteEntitySystem`.

## Подключение из локального NuGet

Из корня репозитория соберите пакеты. Анализатор и RefMagic входят в пакет ядра.

```powershell
dotnet pack LiteEntitySystem -c Release -o artifacts/feed
dotnet pack LiteEntitySystem.WebRTC -c Release -o artifacts/feed
$lesFeed = (Resolve-Path artifacts/feed).Path
```

В игровом проекте замените прежнюю ссылку на LiteEntitySystem следующими ссылками. Для проекта без WebRTC достаточно первого пакета.

```xml
<ItemGroup>
  <PackageReference Include="HealthLiteEntitySystem" Version="1.3.0-health.2" />
  <PackageReference Include="HealthLiteEntitySystem.WebRTC" Version="1.3.0-health.2" />
</ItemGroup>
```

Восстановите проект командой `dotnet restore MyGame.csproj --source $lesFeed --source https://api.nuget.org/v3/index.json` или добавьте каталог feed в NuGet.Config проекта. WebRTC-пакет автоматически добавляет les-webrtc.js в AppBundle при сборке для browser-wasm. Для trimming сохраните поля своих сетевых типов по инструкции ниже. Работающий потребитель с переключением между ProjectReference и PackageReference, команды запуска трёх клиентов и искусственная задержка описаны в [MiniShooter](Examples/MiniShooter/README.md).

## Проверка на .NET 10 и в Chrome

Из корня репозитория выполните команды с SDK .NET 10. Для браузерных команд установите workload этого же SDK.

```sh
dotnet test LiteEntitySystem.sln -c Release -p:GeneratePackageOnBuild=false
dotnet workload install wasm-tools
dotnet build BrowserSmoke -c Debug -p:GeneratePackageOnBuild=false
python -m http.server 8000 --bind 127.0.0.1 --directory BrowserSmoke/bin/Debug/net10.0-browser/browser-wasm/AppBundle
```

Откройте [локальную страницу теста](http://127.0.0.1:8000/) в Chrome. Страница показывает `PASS` или `FAIL`, а консоль браузера выводит хеш схемы, количество тиков и повторных шагов симуляции либо стек ошибки. Сервер раздаёт статические файлы. Оба менеджера LES работают внутри браузера.

Для WASM AOT выполните следующие команды и откройте [страницу AOT-сборки](http://127.0.0.1:8001/).

```sh
dotnet publish BrowserSmoke -c Release -p:RunAOTCompilation=true -p:GeneratePackageOnBuild=false
python -m http.server 8001 --bind 127.0.0.1 --directory BrowserSmoke/bin/Release/net10.0-browser/browser-wasm/AppBundle
```

В Windows при ошибке mono-aot-cross `The specified response file can not be read` используйте временный каталог с ASCII-путём. Из корня этого проекта в PowerShell перед публикацией можно выполнить следующие команды.

```powershell
$lesTemp = New-Item -ItemType Directory -Force BrowserSmoke/obj/compiler-temp
$env:TEMP = $lesTemp.FullName
$env:TMP = $lesTemp.FullName
```

### Поля сетевой модели при trimming

LES находит закрытые поля через reflection. Скопируйте [NetworkFields.xml](BrowserSmoke/NetworkFields.xml) в браузерный проект и замените `BrowserSmoke` на имя сборки своей сетевой модели. Добавьте такие же записи для остальных сборок с сущностями, базовыми классами, SyncableField и типами сетевых данных. Подключите дескриптор в проекте, который публикуете.

```xml
<ItemGroup>
  <TrimmerRootDescriptor Include="NetworkFields.xml" />
</ItemGroup>
```

## WebRTC и выделенный сервер

Добавьте ProjectReference на `LiteEntitySystem.WebRTC/LiteEntitySystem.WebRTC.csproj`. Сервер использует `net10.0`, браузерное приложение — `net10.0-browser` с RID `browser-wasm`. Адаптер доступен в пространстве имён `LiteEntitySystem.Transport`. Для браузера положите файл `les-webrtc.js` рядом с `index.html`. В проекте на Microsoft.NET.Sdk это делает следующий элемент.

```xml
<WasmExtraFilesToDeploy Include="../LiteEntitySystem.WebRTC/les-webrtc.js" />
```

На клиенте вызовите `await WebRtcNetPeer.ConnectAsync(offerUrl)` и передайте полученный peer в конструктор ClientEntityManager. В каждом кадре вызывайте `peer.Poll(packet => client.Deserialize(packet.Span))` перед `client.Update()`. Обрабатывайте результат Deserialize в игровом коде. Когда Poll возвращает false, прочитайте `peer.Error`, завершите сессию и вызовите Dispose. Повторное подключение создаёт новый peer и клиентский менеджер.

На сервере HTTP-обработчик принимает POST с типом `application/sdp`, передаёт тело в `WebRtcNetPeer.AcceptAsync` и возвращает `Answer` с тем же типом содержимого. Передайте полученный `Peer` в цикл симуляции. Когда `IsOpen` станет true, вызовите `server.AddPlayer(peer)`. Продолжайте вызывать Poll в том же цикле и передавайте пакеты в `server.Deserialize(peer, packet.Span)`. Проверяйте Poll также во время ожидания открытия. При разрыве удалите игрока из мира и освободите peer. Полный пример с очередью между HTTP и симуляцией находится в [NetworkSmoke/Program.cs](NetworkSmoke/Program.cs).

Канал 0 доставляет бинарные сообщения надёжно и по порядку. Канал 1 использует unordered delivery с нулём повторов. Максимум для ненадёжного пакета — 1200 байт, для надёжного — 256 КиБ в пределах согласованного SCTP-лимита. Сжатое начальное состояние мира должно помещаться в одно надёжное сообщение. Приёмная очередь каждого peer ограничена 256 пакетами и 1 МиБ, отправка проверяет bufferedAmount каждого канала с порогом 1 МиБ. При перегрузке допускается отбрасывание ненадёжных пакетов. Ошибка надёжной отправки или переполнение надёжной очереди завершает сессию через Poll. Тайм-аут обмена SDP и тайм-аут отсутствия входящих пакетов — по 15 секунд.

Тестовый сервер привязан к loopback. Для развёртывания задайте адрес сервера и диапазон UDP-портов в AcceptAsync, откройте этот диапазон и обслуживайте страницу и signaling через HTTPS. Для клиентов за NAT можно передать настройки STUN/TURN через `iceServersJson` в ConnectAsync (массив RTCIceServer) и `iceServers` в AcceptAsync (URI серверов ICE). Проверенная локальная конфигурация обходится без внешних ICE-серверов.

### Воспроизведение сетевого теста

Опубликуйте BrowserSmoke с WASM AOT приведённой выше командой. Из корня репозитория запустите в первом терминале сервер, во втором — нативный клиент.

```sh
dotnet build NetworkSmoke -c Release -p:GeneratePackageOnBuild=false
dotnet NetworkSmoke/bin/Release/net10.0/NetworkSmoke.dll server BrowserSmoke/bin/Release/net10.0-browser/browser-wasm/AppBundle
```

```sh
dotnet NetworkSmoke/bin/Release/net10.0/NetworkSmoke.dll client
```

Откройте [сетевой сценарий](http://127.0.0.1:14571/?network) в Chrome. Страница запускает два подключения подряд. Нативный клиент остаётся на UDP-порту сервера 14572 и подтверждает согласованные позиции обоих игроков. Успех обозначают PASS на странице, два сообщения LiteNetLib с номерами раундов и завершение нативного клиента с кодом 0. Сервер пишет числа потерь, перестановок и пропусков во время 350-мс паузы. Для нового прогона перезапустите сервер и нативный клиент.

## Native AOT на Windows x64

Сервер и клиент `NetworkSmoke` публикуются одним исполняемым файлом. Для повторения проверки нужны SDK .NET 10 и инструменты сборки C++ для x64. Из корня репозитория в PowerShell выполните команды ниже. Режим `local` запускает DirectConnection и проверяет репликацию, RPC, prediction, rollback и lag compensation.

```powershell
dotnet publish NetworkSmoke -c Release -r win-x64 -p:PublishProfile=Native -p:GeneratePackageOnBuild=false
& ./NetworkSmoke/bin/Release/net10.0/win-x64/publish/NetworkSmoke.exe local
```

Для общей сессии с браузером используйте опубликованный выше WASM AOT AppBundle. Запустите первую команду в одном терминале, вторую в другом и откройте [сетевой сценарий](http://127.0.0.1:14571/?network).

```powershell
& ./NetworkSmoke/bin/Release/net10.0/win-x64/publish/NetworkSmoke.exe server BrowserSmoke/bin/Release/net10.0-browser/browser-wasm/AppBundle
& ./NetworkSmoke/bin/Release/net10.0/win-x64/publish/NetworkSmoke.exe client
```

В своём приложении на `net10.0` включите `PublishAot` в проекте приложения или в его профиле публикации. `ProjectReference` выбирает версию LES для `net8.0`. Добавьте `TrimmerRootDescriptor` для полей LES и всех пространств имён сетевой модели, включая базовые классы, вложенные типы и RPC. Примеры находятся в [Native.pubxml](NetworkSmoke/Properties/PublishProfiles/Native.pubxml) и [NetworkFields.xml](NetworkSmoke/NetworkFields.xml).

Для WebRTC на win-x64 распространяйте `datachannel.dll`, `libcrypto-3-x64.dll` и `libssl-3-x64.dll` рядом с исполняемым файлом. DataChannelDotnet 1.3.1 выдаёт предупреждение IL3000 об `Assembly.Location`. Загрузка этих DLL и обмен по обоим каналам проверены из каталога публикации. Linux Native AOT требует отдельной проверки на Linux.

## Оригинальная LiteEntitySystem

Pure C# HighLevel API for multiplayer games using .NET Standard 2.1

[![Made in Ukraine](https://img.shields.io/badge/made_in-ukraine-ffd700.svg?labelColor=0057b7)](https://stand-with-ukraine.pp.ua)

**Discord chat**: [![Discord](https://img.shields.io/discord/501682175930925058.svg)](https://discord.gg/FATFPdy)

[Little Game Example on Unity](https://github.com/RevenantX/LiteEntitySystemUnityExample)

[Documentation](https://revenantx.github.io/LiteEntitySystem/index.html)

## Build

### [NuGet](https://www.nuget.org/packages/LiteEntitySystem/) [![NuGet](https://img.shields.io/nuget/v/LiteEntitySystem?color=blue)](https://www.nuget.org/packages/LiteEntitySystem/) [![NuGet](https://img.shields.io/nuget/vpre/LiteEntitySystem)](https://www.nuget.org/packages/LiteEntitySystem/#versions-body-tab) [![NuGet](https://img.shields.io/nuget/dt/LiteEntitySystem)](https://www.nuget.org/packages/LiteEntitySystem/) 

### [Releases](https://github.com/RevenantX/LiteEntitySystem/releases) [![GitHub (pre-)release](https://img.shields.io/github/release/RevenantX/LiteEntitySystem/all.svg)](https://github.com/RevenantX/LiteEntitySystem/releases)

## Manual installation notices

Please use Roslyn Analyzer (inside AnalyzerBinary) to prevent errors when assigning SyncVars.
Only SyncVar.Value can be changed (never do x = new SyncVar())

## Features

* .NET Standard 2.1 and pure C# (but with some IL magic)
* Can be used with Unity (2021.2 and later), Godot, Monogame or just pure .net
* Can be used for creation any multiplayer game (2d,3d,4d,...), but best suited for fast paced games like FPS/TPS shooters and action rpg
* Can handle up to 255 players on one instance
* Works with Unity IL2CPP
* Epic speed
* Lag compensation
* Serialization of custom types (like strings,lists,arrays,jsons,etc)
* Synchronized variables (with optional notifications on change)
* Client-side prediction
* Client-side spawn prediction (as example for projectiles prediction)
* Remote procedure calls (RPC) with compile-time checks
* Client input system
* Basic hierarchy system (childs, parent)
* Controllers and Pawns concept
* Interpolation system (local and remote for smooth visuals)
* Delta-compressed state synchronization and input
* LZ4 compression of initial world state
* Also works as game logic engine
* LiteNetLib as default transport, but you can implement any other transport
* Direct connection transport for zero latency local tests or singleplayer mode in multiplayer game

## Dependencies

* LiteNetLib 2.x: https://github.com/RevenantX/LiteNetLib
* LZ4: https://github.com/MiloszKrajewski/K4os.Compression.LZ4

## Support developer
* [!["Buy Me A Coffee"](https://www.buymeacoffee.com/assets/img/custom_images/orange_img.png)](https://www.buymeacoffee.com/revx)

* USDT TRC20: `TE5eBgq8SyEeZFKtCgZG9GwL34sANmbc67`

* USDT BEP20/ERC20: `0x4c0D6DC76c6A6B354f5ec6c9e51893fFC6510d1E`

* Bitcoin: `bc1q269ecs8r5vnrum5qr5j98sdglhnxlulv0f6egd`
