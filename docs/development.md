# Сборка и устройство проекта

## Окружение

- Windows 10/11 x64, PowerShell 7 для основных скриптов, Windows PowerShell 5.1
  для генерации COM-интерфейсов eTransmit.
- .NET SDK 8, Git; Visual Studio/Rider/VS Code по желанию.
- AutoCAD 2024 с установленными API-библиотеками и
  `%CommonProgramFiles%/Autodesk Shared/AcETransmit20.tlb`.
- Для проверки реальной печати: настольные Word и Excel.
- Доступ к NuGet; для установщика также используется NSIS 3.13.

DLL AutoCAD не включаются в репозиторий. По умолчанию они ищутся в
`C:\Program Files\Autodesk\AutoCAD 2024`. Путь можно передать параметром сборки.
Генератор читает установленную TLB без регистрации её в системе.

## Скачать код

```powershell
git clone https://github.com/merkodasha11-prog/documentation-release.git
cd documentation-release
```

Для собственной разработки можно сначала создать Fork и клонировать его.

## Собрать приложение

Из корня проекта:

```powershell
.\build.ps1 -Portable -NoShortcuts
```

Сначала собирается CAD-модуль .NET Framework 4.8, затем приложение WPF .NET 8
с этим модулем внутри. Отдельная установка модуля не нужна. `-Portable` включает
среду .NET в EXE. Без этого ключа требуется .NET Desktop Runtime 8 x64.

Результат: `dist/Выпуск документации/ReleaseBuilder.exe`, значок и папка лицензий.
`-NoShortcuts` предотвращает создание ярлыков сборочным скриптом.

Если AutoCAD установлен в другой папке:

```powershell
.\build.ps1 -Portable -NoShortcuts -AutoCADDir 'D:\Autodesk\AutoCAD 2024'
```

## Собрать установщик

```powershell
.\build-installer.ps1 -NoShortcuts
```

Скрипт публикует переносимую сборку, при необходимости скачивает официальный
NSIS 3.13 в `.tools`, затем создаёт `output/installer/Выпуск документации 1.0.5 — установщик.exe`.
Для уже собранного приложения: `.\build-installer.ps1 -SkipPublish`.
Установщик работает для текущего пользователя, включает EXE, значок и лицензии.
Word, Excel и AutoCAD устанавливаются отдельно.

## Карта кода

| Каталог | Назначение |
| --- | --- |
| `app/ReleaseBuilder` | WPF-интерфейс, темы, редактор текста и расстановка штампов |
| `app/ReleaseBuilder.Core` | Распознавание папок, конфигурации, порядок документов |
| `app/ReleaseBuilder.Engine` | Экспорт Office, управление CAD, PDF и архив передачи |
| `app/ReleaseBuilder.Cad2024` | Встроенный модуль AutoCAD 2024 |
| `app/ReleaseBuilder.Checks` | Проверки структуры, профилей, сортировки и даты |
| `app/ReleaseBuilder.Diagnostics` | Изолированные диагностические сценарии |
| `installer` | Сценарий установщика NSIS |
| `tools` | Проверки установщика, PDF, графики и вспомогательные скрипты |

Текст штампа и цвета находятся в `ReleaseOptions`; общий расчёт строк/шрифта —
в `SignalStampLayout`, запись отметок — в `PdfService`. Предпросмотр WPF использует
тот же расчёт. Положения штампов привязаны к ключам страниц, а не к порядку на экране.

## Проверки без печати рабочих документов

Проверка нумерации: `ReleaseBuilder.Diagnostics.exe --check-numbering <папка отчёта>`.
Создаёт тестовые PDF и проверяет стадии П/Р, старые профили, независимые галочки,
сохранение ручного выбора, сквозной счёт, поворот страниц, шрифт и его встраивание.
`NumberingFont` выбирает установленный GOST/ESKD TTF, не включает сторонние шрифты
в приложение и не подменяет отсутствующий чертёжный шрифт офисным.

Проверки ядра не требуют AutoCAD или Office:

```powershell
dotnet run --project app/ReleaseBuilder.Checks -c Release
```

После сборки CAD-модуля и при доступных API AutoCAD:

```powershell
dotnet run --project app/ReleaseBuilder.Diagnostics -c Release -- --check-source-folders
dotnet run --project app/ReleaseBuilder.Diagnostics -c Release -- --check-renamed-documents
dotnet run --project app/ReleaseBuilder.Diagnostics -c Release -- --check-source-reconciliation
dotnet run --project app/ReleaseBuilder.Diagnostics -c Release -- --check-missing-references
dotnet run --project app/ReleaseBuilder.Diagnostics -c Release -- --check-native-archive
dotnet run --project app/ReleaseBuilder.Diagnostics -c Release -- --check-stamp-text output/pdf/stamp-check
& '.\dist\Выпуск документации\ReleaseBuilder.exe' --check-release-options output/ui-check
.\tools\Check-Installer.ps1
```

`--check-release-options` проверяет профили/дату/цвета на отдельной фикстуре
и рендерит отсоединённое дерево WPF без показа нативных окон.

`--check-dst-content <папка задания> <папка отчёта>` проверяет регрессию отказа
после eTransmit на копиях и читает сохранённые PDF/ZIP задания. `SheetSetContent`
декодирует DST только для чтения и исключает из отпечатка ровно два корневых
маркера сохранения (`FileRevision`, `DbFingerPrint`). Содержимое листов,
пользовательские свойства с теми же именами и параметры eTransmit остаются в проверке.
`SheetSetState.Accept` подтверждает исходный хеш, неизменный отпечаток содержимого
и текущий файл, прежде чем сдвинуть только DST-хеш финальной проверки.
Проверка установщика выполняется с `/S /TESTMODE` в отдельной папке, проверяет
запуск, удаление, сохранность настроек/ярлыков и пользовательского файла.

Для независимого чтения цветов PDF можно установить Python с `pypdf` и запустить
`python tools/Check-StampColors.py output/pdf/stamp-check`.
`Review-Pdf.py` использует также Pillow и `pdftoppm` из Poppler.
`Validate-Release.py` относится к конкретной исторической тестовой структуре;
для другого комплекта ожидаемые количества листов и файлов нужно адаптировать.

Полный экспорт Office/AutoCAD требует установленного ПО и подготовленных документов.
Проводите его на копии своего комплекта, сохраняя оригиналы. В репозиторий не входят
реальные проекты, ведомости, подшивки, журналы и результаты таких проверок.

## Выпустить новую версию

1. Измените номер версии приложения, установщика и имена выпусков в скриптах/документации.
2. Обновите `CHANGELOG.md`, соберите приложение и установщик, выполните проверки.
3. Зафиксируйте исходники и создайте тег версии, например `v1.1`.
4. В GitHub Releases прикрепите установщик, описание изменений и SHA-256.
5. После загрузки проверьте доступность файлов и соответствие контрольной суммы.

Пользовательские настройки остаются вне репозитория. `.gitignore` исключает
временные результаты, резервные копии, сборки, ярлыки и локальные конфигурации.
