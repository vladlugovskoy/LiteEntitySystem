# MiniShooter

Арена на 800 × 500 с выделенным сервером LES на 30 Гц. WASD перемещает игрока, мышь задаёт направление, левая кнопка стреляет. Голубой квадрат — ваш игрок, оранжевые — остальные. Сервер проверяет пересечение луча с препятствиями и историческими позициями игроков. Четыре попадания по 25 HP приводят к смерти, через две секунды игрок возвращается с 100 HP. Jitter2 вычисляет пересечения ограничивающих прямоугольников в плоскости XY, Raylib-cs рисует игру.

## Подготовка

Команды ниже рассчитаны на Windows x64, PowerShell и SDK .NET 10. Для Native AOT установите инструменты MSVC x64 и Windows SDK (рабочая нагрузка «Разработка классических приложений на C++»). Для браузера нужен Chrome с WebGL. Из корня репозитория:

```powershell
dotnet workload install wasm-tools
Set-Location Examples/MiniShooter
dotnet restore MiniShooter.sln
dotnet build Client/Client.csproj -c Release
dotnet build Server/Server.csproj -c Release
$lesTmp = New-Item -ItemType Directory -Force Client/Browser/obj/compiler-temp
$env:TMP = $env:TEMP = $lesTmp.FullName
dotnet publish Client/Browser -c Release -p:RunAOTCompilation=true -m:1
```

Используйте ASCII-путь для временного каталога wasm-tools. Для обычной браузерной публикации выполните `dotnet publish Client/Browser -c Release -p:RunAOTCompilation=false -m:1`. Обе команды пишут в один AppBundle. При AOT компилируются игровая логика, LES, WebRTC и Jitter2. В SDK 10.0.404 компилятор Mono аварийно завершается на Raylib-cs 8.1.0, поэтому его управляемые привязки выполняет интерпретатор. Сама raylib статически слинкована в WASM. Профиль использует линковку -O1 для совместимости поставляемого raylib.a с wasm-opt из wasm-tools 10.0.15.

## Одна сессия

Откройте три терминала в `Examples/MiniShooter`. В первом запустите сервер:

```powershell
dotnet run --project Server -c Release
```

Во втором и третьем независимо выполните одну и ту же команду:

```powershell
dotnet run --project Client/Client.csproj -c Release --no-build
```

В четвёртом терминале откройте страницу:

```powershell
Start-Process 'http://127.0.0.1:14571/'
```

HTTP-порт 14571 обслуживает страницу и SDP, UDP-порт 14572 — LiteNetLib. WebRTC также использует локальные порты ICE. Для браузера опубликуйте бандл до запуска сервера. Чтобы добавить задержку 100 мс и 10% случайных потерь в исходящий ненадёжный поток обоих транспортов, запустите сервер с параметрами:

```powershell
dotnet run --project Server -c Release -- --delay-ms 100 --loss-percent 10
```

Перемещайтесь вокруг препятствий, постреляйте по второму игроку, затем закройте и снова откройте страницу. Над игроками показано здоровье. HUD показывает FPS, приблизительное время возврата метки ввода через серверный снимок, число игроков, транспорт и частоту тиков. Время возврата включает ожидание серверного снимка.

## Native AOT и проверка механики

```powershell
dotnet publish Server -c Release -r win-x64 -p:GameNativeAot=true -p:IlcSingleThreaded=true -m:1
dotnet publish Client/Client.csproj -c Release -r win-x64 -p:GameNativeAot=true -p:IlcSingleThreaded=true -m:1
& ./Server/bin/Release/net10.0/win-x64/publish/Server.exe --check
& ./Server/bin/Release/net10.0/win-x64/publish/Server.exe Client/Browser/bin/Release/net10.0-browser/browser-wasm/AppBundle
```

В отдельных терминалах запустите `& ./Client/bin/Release/net10.0/win-x64/publish/Client.exe`. Сохраняйте DLL из каталога публикации рядом с exe. Для обычного .NET проверка двух клиентов через DirectConnection запускается командой `dotnet run --project Server -c Release -- --check`.

## Потребление пакетов

По умолчанию пример использует ProjectReference. Для сборки пакетов и запуска того же примера с PackageReference из каталога MiniShooter:

```powershell
dotnet pack ../../LiteEntitySystem -c Release -o ../../artifacts/feed
dotnet pack ../../LiteEntitySystem.WebRTC -c Release -o ../../artifacts/feed
dotnet run --project Server -c Release -p:UseLocalPackages=true -- --check
dotnet publish Client/Browser -c Release -p:UseLocalPackages=true -p:RunAOTCompilation=true -m:1
```

Параметр `-p:UseLocalPackages=true` также работает с нативным клиентом и при публикации Native AOT. `NetworkFields.xml` сохраняет поля LES и игровой сборки Shared. Транспортный пакет поставляет браузерный модуль les-webrtc.js через buildTransitive.
