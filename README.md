# Clear Uninstall

Портативная программа для Windows: список установленных программ, удаление следов, файлов и мусора. Файлы удаляются сразу, в корзину ничего не попадает. Программа не ставит себя в `C:\Program Files`.

В репозитории только исходники. Готового exe там нет: папка `dist` не хранится в git.

## Что нужно на другом компьютере

- Windows 10 или 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) — нужен только для сборки

Проверить, что SDK установлен:

```powershell
dotnet --version
```

Должна показаться версия `8.x`. Если команды `dotnet` нет, установите SDK по ссылке выше и откройте новое окно PowerShell.

## Как запустить

```powershell
git clone https://github.com/shasl-git/uninstall-tool.git
cd uninstall-tool
dotnet publish src\ClearUninstall\ClearUninstall.csproj -c Release -r win-x64 --self-contained true -o dist
.\dist\ClearUninstall.exe
```

Сборка один раз создаёт `dist\ClearUninstall.exe`. Этот файл можно запускать без установленного .NET: всё нужное уже внутри. На этом же компьютере дальше достаточно открывать exe, заново собирать не нужно.

Ярлык рядом с exe, по желанию:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\Install.ps1
```

Он появится как `dist\Clear Uninstall.lnk`. За пределы папки проекта ничего не копируется.

Чтобы снести программу из `C:\Program Files` или править общесистемный реестр, запустите `ClearUninstall.exe` от имени администратора.
