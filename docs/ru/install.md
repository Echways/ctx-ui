# Установка

[English](../en/install.md) · [Русский](install.md) · [Документация](README.md)

Установить ctx-ui можно через systemd или Docker. В Docker можно использовать
встроенный Caddy или reverse proxy на хосте. В обоих случаях используется
команда `ctx-ui`.

Платформы: Linux x86_64, aarch64. Сборок под Windows, macOS, Alpine нет.

## Бинарник и systemd

Нужны root, systemd, `curl`, `tar`, `sha256sum`, `runuser`, `useradd`.

```bash
curl -fsSL https://github.com/Echways/ctx-ui/releases/latest/download/install.sh | sudo bash
```

Установщик спрашивает два адреса (только при первой установке):

- внешний адрес — его видят клиенты, например `https://mcp.example.com`;
  с него начинаются адреса клиентов и панели;
- адрес прослушивания — по умолчанию `http://127.0.0.1:8080`, доступен
  только локальному обратному прокси.

Без терминала значения берутся из параметров или переменных:

| Параметр | Переменная | По умолчанию |
| --- | --- | --- |
| `--public-url` | `CTX_UI_PUBLIC_URL` | `http://localhost:8080` |
| `--listen` | `CTX_UI_LISTEN` | `http://127.0.0.1:8080` |
| `--version` | `CTX_UI_VERSION` | версия релиза, из которого взят установщик |
| `--archive <файл>` | — | скачать из релиза |
| — | `CTX_UI_DOWNLOAD_URL` | страница релиза; зеркало с архивом и `SHA256SUMS` |

```bash
curl -fsSL https://github.com/Echways/ctx-ui/releases/latest/download/install.sh \
    | sudo bash -s -- --public-url https://mcp.example.com
```

Архив сверяется с `SHA256SUMS` релиза; при несовпадении установка
прерывается, ничего не изменив.

Если `/etc/ctx-ui/ctx-ui.env` уже есть, он сохраняется, а `--public-url` и
`--listen` игнорируются. Меняйте файл и перезапускайте сервис.

### Расположение

| Путь | Содержимое | При обновлении |
| --- | --- | --- |
| `/opt/ctx-ui/` | программа | заменяется |
| `/etc/ctx-ui/ctx-ui.env` | настройки | сохраняются |
| `/var/lib/ctx-ui/` | база, ключи | сохраняются |
| `/usr/local/bin/ctx-ui` | обёртка CLI | заменяется |
| `/etc/systemd/system/ctx-ui.service` | unit | заменяется |

Сервис работает от системного пользователя `ctx-ui`. CLI запускается через
`sudo`; обёртка сама читает `ctx-ui.env` и переключается на `ctx-ui`.

Шлюз, CLI и API по умолчанию отвечают на английском. Для русского добавьте
в `/etc/ctx-ui/ctx-ui.env` строку `CtxUi__Language=ru` и выполните
`sudo systemctl restart ctx-ui`; подробнее — в
[Настройки](configuration.md#язык).

### TLS

Сервис говорит по чистому HTTP. Перед ним ставится обратный прокси.

Caddy:

```
mcp.example.com {
	reverse_proxy 127.0.0.1:8080
}
```

nginx:

```nginx
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}

server {
    listen 443 ssl;
    server_name mcp.example.com;
    ssl_certificate /etc/nginx/tls/fullchain.pem;
    ssl_certificate_key /etc/nginx/tls/privkey.pem;
    client_max_body_size 64m;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_http_version 1.1;
        proxy_set_header Host $http_host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        proxy_buffering off;
        proxy_read_timeout 1h;
        access_log off;
    }
}
```

Блок `map` ставится в `http`.

Замените домен и пути к сертификату и ключу на свои. Лимит 64 МиБ позволяет
передать максимальный запрос, который поддерживает шлюз. Его можно снизить,
если на всех инбаундах лимит меньше. Даже при отключённом журнале доступа
пути запросов могут попасть в журнал ошибок. Ограничьте доступ к нему
и удаляйте пути перед отправкой журналов во внешние системы.

| Директива | Зачем |
| --- | --- |
| `proxy_buffering off` | потоковые ответы MCP (SSE) |
| `Upgrade`, `Connection` | WebSocket панели |
| `X-Forwarded-Proto` | флаг `Secure` у cookie панели, редиректы на `https` |
| `access_log off` | в путях токен (`/k/<токен>/…`) и секретный путь панели |
| `proxy_read_timeout 1h` | долгие потоки MCP |

Caddy делает всё это сам.

### Панель

```bash
sudo ctx-ui admin add admin          # логин, пароль, адрес панели
sudo ctx-ui admin password admin     # новый пароль
sudo ctx-ui admin path               # адрес панели
```

### Остановка и запуск

```bash
sudo ctx-ui down     # остановить сервис, после перезагрузки он не поднимется
sudo ctx-ui up       # запустить и вернуть автозапуск
```

`down` останавливает весь процесс: панель, API и шлюз. Настройки и данные
остаются; `update` запускает сервис снова.

### Обновление

Нажмите на версию под названием панели, чтобы проверить наличие стабильного
релиза. Если ctx-ui установлен как systemd-сервис штатным установщиком,
кнопка **Начать обновление** скачает и проверит архив, затем перезапустит
сервис. Настройки и данные сохраняются. После перезапуска откройте панель
снова и проверьте версию. Если версия осталась прежней, посмотрите журнал
командой `sudo journalctl -u 'ctx-ui-update@*'`. Старую установку сначала
обновите командой ниже, чтобы добавить systemd-сервис обновления. В Docker
панель показывает ссылку на релиз.

```bash
sudo ctx-ui update           # последний релиз
sudo ctx-ui update 0.1.4     # конкретная версия
ctx-ui version               # установленная версия
```

`update` скачивает установщик релиза и запускает его: архив сверяется с
`SHA256SUMS`, настройки и данные сохраняются, сервис перезапускается. Если
эта версия уже работает, ничего не меняется. Повторный запуск команды
установки делает то же самое.

### Удаление

```bash
sudo ctx-ui uninstall              # всё: программа, настройки, данные, пользователь
sudo ctx-ui uninstall --keep-data  # только программа
```

`uninstall` останавливает сервис и удаляет `/opt/ctx-ui`, unit и команду
`ctx-ui`, затем `/etc/ctx-ui`, `/var/lib/ctx-ui` и пользователя `ctx-ui`.
Все inbounds, клиенты, администраторы и ключи шифрования теряются; если они
могут понадобиться, сначала сделайте [резервную копию](#резервная-копия).
Команда просит ввести `yes`; `--yes` пропускает вопрос, без терминала он
обязателен. С `--keep-data` настройки, данные и пользователь остаются, и
следующая установка их подхватит.

То же делает установщик, если команды `ctx-ui` уже нет:

```bash
curl -fsSL https://github.com/Echways/ctx-ui/releases/latest/download/install.sh \
    | sudo bash -s -- --uninstall
```

Удаляет программу, unit и CLI; настройки и данные остаются. С `--purge`
удаляются ещё `/etc/ctx-ui`, `/var/lib/ctx-ui` и пользователь `ctx-ui`.

## Docker и Caddy

Нужны Docker Compose, домен, указывающий на сервер, открытые порты 80 и
443. Сертификат получает Caddy.

```bash
VERSION=0.1.4
curl -fsSL https://github.com/Echways/ctx-ui/releases/download/v$VERSION/ctx-ui-$VERSION-docker.tar.gz | tar -xz
cd ctx-ui
cp .env.example .env
```

`.env`:

```
CTX_UI_VERSION=0.1.4
CTX_UI_DOMAIN=mcp.example.com
CTX_UI_LANGUAGE=ru
```

`CTX_UI_LANGUAGE=ru` переводит шлюз, CLI и API на русский; без этой строки
они отвечают на английском.

```bash
docker compose up -d
docker compose exec ctx-ui ctx-ui admin add admin
docker compose exec ctx-ui ctx-ui inbound add learn --url https://learn.microsoft.com/api/mcp
docker compose exec ctx-ui ctx-ui client add "Иванов" --inbound learn
```

Контейнер работает не от root, без capabilities; порт 8080 не
публикуется, наружу смотрит только Caddy. Данные в томе `ctx-ui-data`.

### Docker за внешним reverse proxy

Распакуйте Docker-архив релиза, в котором есть `compose.external-proxy.yaml`,
и скопируйте `.env.example` в `.env`. Сохраните версию из архива и задайте
в `.env` следующие значения.

```dotenv
COMPOSE_FILE=compose.external-proxy.yaml
CTX_UI_PUBLIC_URL=https://mcp.example.com:9443
CTX_UI_PORT=8080
```

Compose запускает только ctx-ui и публикует его на `127.0.0.1:8080`.
Локальный порт можно изменить через `CTX_UI_PORT`. В `CTX_UI_PUBLIC_URL` укажите
адрес для клиентов, включая порт HTTPS, если он отличается от 443.

Для OAuth задайте один канонический внешний HTTPS-адрес в `CTX_UI_PUBLIC_URL`
(`CtxUi__PublicUrl` без Docker). На нём доступны метаданные и OAuth-эндпоинты
для всех `/mcp/<slug>`. Туннель можно направить на тот же экземпляр. Если
клиенты подключаются через публичное имя туннеля, укажите его HTTPS-адрес в
настройке и в MCP-адресах клиентов. Оставьте бэкенд закрытым извне.
Настройте прокси принимать публичное имя и передавать его в `Host` для
внешних провайдеров входа. Передавайте внешнюю схему `https` в `X-Forwarded-Proto`.

Смена внешнего адреса меняет OAuth issuer и идентификаторы ресурсов MCP.
Обновите адреса и заново подключите OAuth-клиентов. Токены доступа со старым
идентификатором ресурса и запросы обновления к прежнему issuer могут перестать
работать. При обновлении без смены домена или порта сохраните текущий адрес.

Если Caddy уже запущен на хосте, добавьте сайт в его конфигурацию и перечитайте её.

```caddyfile
https://mcp.example.com:9443 {
    reverse_proxy 127.0.0.1:8080
}
```

Запустите ctx-ui и создайте администратора.

```bash
docker compose up -d
docker compose exec ctx-ui ctx-ui admin add admin
```

Установщик также может выбрать файл явно командой
`docker compose -f compose.external-proxy.yaml up -d`. При переходе со
встроенного Caddy сначала выполните `docker compose -f compose.yaml down`.
Оба варианта используют один том данных в пределах одного проекта Compose.

### Обновление

В каталоге `ctx-ui` задайте в `.env` нужный тег релиза для `CTX_UI_VERSION`. Затем выполните команду.

```bash
docker compose pull ctx-ui && docker compose up -d
```

Compose скачает новый образ и пересоздаст контейнер; данные остаются в томе.

## Резервная копия

| Способ | Данные | Настройки |
| --- | --- | --- |
| бинарник | `/var/lib/ctx-ui/` | `/etc/ctx-ui/ctx-ui.env` |
| Docker | том `ctx-ui-data` | `.env` |

`ctx-ui backup <каталог>` записывает согласованную копию базы и каталога
`keys/`, сервис при этом продолжает работать. Каталог должен не существовать
или быть пустым. Копировать файл базы работающего сервиса нельзя: SQLite
держит свежие изменения в `ctx-ui.db-wal`, и простая копия может выйти
несогласованной. Без `keys/` сохранённые токены и заголовки upstream не
расшифровать; подробнее — в [Настройки](configuration.md#каталог-данных).

Бинарник (команда работает от пользователя `ctx-ui`, поэтому ей нужен
каталог, куда этот пользователь может писать):

```bash
backup=/var/backups/ctx-ui-$(date +%F)
sudo install -d -o ctx-ui -g ctx-ui -m 700 "$backup"
sudo ctx-ui backup "$backup"
```

Docker, в каталоге `ctx-ui`:

```bash
(
    set -eu
    umask 077
    backup=$(mktemp -d ./backup-XXXXXXXX)
    remote=/data/${backup##*/}
    docker compose exec -T ctx-ui ctx-ui backup "$remote"
    docker compose cp "ctx-ui:$remote/." "$backup/"
    test -s "$backup/ctx-ui.db"
    test -d "$backup/keys"
    docker compose exec -T ctx-ui rm -r -- "$remote"
    echo "$backup"
)
```

Файл настроек (`ctx-ui.env` или `.env`) хранится рядом с копией.

В копию входят и установленные [расширения панели](extensions.md) с их данными.

### Восстановление

Используйте завершённую копию из доверенного источника и соответствующие
настройки. Выполняйте блоки Bash в одной оболочке. Задайте абсолютный путь
в `backup`. Для systemd работайте от root. Проверки требуют sqlite3.
Они не подтверждают, что ключи расшифруют секреты. Перед удалением старых
данных проверьте вход и доступ к сохранённым учётным данным.

```bash
backup=/absolute/path/to/backup
check_copy() {
    local dir=$1 entry
    test -d "$dir" && test -s "$dir/ctx-ui.db" && test -d "$dir/keys" || return 1
    entry=$(find "$dir" ! -type d ! -type f -print -quit) || return 1
    test -z "$entry" || return 1
    entry=$(find "$dir/keys" -maxdepth 1 -name 'key-*.xml' -size +0c -print -quit) || return 1
    test -n "$entry" || return 1
    for suffix in -wal -shm -journal; do
        test ! -e "$dir/ctx-ui.db$suffix" || return 1
    done
    test "$(sqlite3 -readonly "$dir/ctx-ui.db" 'PRAGMA integrity_check')" = ok
}
```

Для systemd каталог данных должен допускать переименование. Для отката
остановите сервис, переместите восстановленный каталог в сторону, верните
напечатанный каталог `previous` на место `/var/lib/ctx-ui` и запустите сервис.

```bash
(
    set -eu
    check_copy "$backup"
    live=/var/lib/ctx-ui
    test -d "$live"
    test ! -L "$live"
    work=$(mktemp -d /var/lib/ctx-ui.restore.XXXXXXXX)
    cp -a -- "$backup" "$work/stage"
    check_copy "$work/stage"
    chown -R ctx-ui:ctx-ui "$work/stage"
    chmod 700 "$work/stage"
    echo "$work/previous"
    systemctl stop ctx-ui
    mv -T "$live" "$work/previous"
    if ! mv -T "$work/stage" "$live"; then
        mv -T "$work/previous" "$live"
        systemctl start ctx-ui
        exit 1
    fi
    systemctl start ctx-ui
)
```

Для Docker работайте из каталога проекта с локальным демоном. Используйте
файл Compose и имя проекта действующей установки. В примере используется
встроенный Caddy. Для внешнего прокси укажите `compose.external-proxy.yaml`.
Исходный том остаётся в исходной конфигурации.

```bash
(
    set -eu
    base=(docker compose -f compose.yaml)
    check_copy "$backup"
    volume=$(docker volume create)
    docker run --rm --mount "type=bind,src=$backup,dst=/from,readonly" \
        --mount "type=volume,src=$volume,dst=/to,volume-nocopy" alpine sh -ec '
        cp -a /from/. /to/
        test -s /to/ctx-ui.db
        test -d /to/keys
        chown -R 1654:1654 /to
        chmod 700 /to'
    override=$(mktemp "$PWD/compose.restore.XXXXXXXX.yaml")
    cat > "$override" <<EOF
services:
  ctx-ui:
    volumes:
      - restored:/data
volumes:
  restored:
    external: true
    name: $volume
EOF
    echo "$override"
    "${base[@]}" -f "$override" config -q
    "${base[@]}" -f "$override" up -d --no-deps --force-recreate --wait ctx-ui
)
```

Сохраните напечатанный файл и добавляйте `-f <путь к файлу>` после основного
файла во всех последующих командах Compose. Для отката повторите последнюю
команду `up` только с исходным файлом Compose и прежними настройками.
