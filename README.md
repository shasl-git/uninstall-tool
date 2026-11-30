# Clear Uninstall

Программа для Windows: список установленных программ, удаление следов, файлов и мусора. Файлы удаляются сразу, в корзину ничего не попадает.

## Скачать

Готовые файлы лежат в [релизах](https://github.com/shasl-git/uninstall-tool/releases/latest). .NET для них ставить не нужно.

- `ClearUninstall-Setup.msi` — установщик. Запустите его, программа появится в меню Пуск и в списке «Приложения». Ставится в `C:\Program Files\Clear Uninstall`. Удаляется оттуда же, через «Приложения».
- `ClearUninstall.exe` — без установки. Скачали и запустили. В `Program Files` ничего не копируется.

Чтобы удалять программы из `C:\Program Files`, запускайте Clear Uninstall от имени администратора.

## Собрать самому

Нужны Windows 10 или 11 и [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/shasl-git/uninstall-tool.git
cd uninstall-tool
dotnet publish src\ClearUninstall\ClearUninstall.csproj -c Release -r win-x64 --self-contained true -o dist
.\dist\ClearUninstall.exe
```

Установщик из исходников:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\Build-Setup.ps1
```

Получится `dist\ClearUninstall-Setup.msi`. Компилятор WiX скрипт скачивает в папку `.tools` внутри проекта и в систему его не ставит.
