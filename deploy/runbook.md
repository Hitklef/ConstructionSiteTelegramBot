# Ранбук: локальна перевірка, перший деплой, обслуговування

Це інструкція для власника, не для агента. Порядок такий, як він справді відбувається: спершу підняти все в себе
на машині й переконатися, що працює, потім руками розгорнути на сервері, а далі так само руками оновлювати
(розділ 5). Кожен розділ самодостатній: не треба читати попередній, щоб виконати наступний.

Всюди, де написано «перевірте», є що перевірити. Якщо перевірка не проходить — далі не йдіть, у розділі
«Коли щось не працює» майже напевно є цей випадок.

---

## 1. Локальна перевірка

Потрібні: Docker з compose. Більше нічого — ані .NET, ані PostgreSQL, ані секретів.

```bash
git clone <репозиторій> ibk-bots
cd ibk-bots
cp deploy/.env.local.example deploy/.env
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.override.yml up --build -d
```

Перший запуск збирає образ — це кілька хвилин. Далі:

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.override.yml logs -f app
```

**Перевірте:** у логах є `Startup check passed` або `Application started`, і

```bash
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:8080/healthz   # 200
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:8080/readyz    # 200
```

`deploy/.env.local.example` вимикає бота (`Bots__Instances__main__Enabled=false`), тож усе це працює без токена:
міграції проходять, база створюється, Mini App обслуговується на внутрішньому порту, у Telegram бот не ходить.
Це навмисно перший крок — якщо тут щось не так, воно не пов'язане з Telegram.

### 1.1. Перевірка в Telegram

Створіть **окремого тестового** бота в @BotFather. Не беріть продакшн-токен: два процеси на одному токені дають
409, і система про це скаже червоним, але працювати нормально не буде.

У `deploy/.env`:

```
Bots__Instances__main__Enabled=true
Bots__Instances__main__Token=<токен тестового бота>
Bots__Instances__main__MonitoringChatId=-1
Seed__FirstAdmin__FullName=<ваше ім'я>
Seed__FirstAdmin__Phone=<ваш номер, +380…>
Seed__FirstAdmin__TelegramUserId=<ваш Telegram id>
```

Три рядки першого адміністратора йдуть разом — Host не стартує з половиною і скаже, якого бракує. Свій Telegram
id дізнайтеся в @userinfobot (число).

`MonitoringChatId` обов'язковий для старту — без нього Host не підніметься і скаже про це. Справжнє значення ви
дізнаєтесь уже від запущеного бота (розділ 1.2), тому зараз поставте `-1` — це підтримуваний стан «групи ще немає»:
Host стартує, у групу нічого не надсилає, запрошення в групу новим адміністраторам не шле, а у підсумку старту буде
рядок `monitoring chat not configured yet`. Більше нічого не станеться.

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.override.yml up -d
```

**Перевірте:** напишіть боту `/start`. Оскільки ваш id посіяно, він одразу покаже меню, а в ньому **⚙️ Адмін**
(номер він попросить лише в людини, яку ще не знає). Якщо ⚙️ немає — ви не той, кого посіяли першим
адміністратором: подивіться `Seed__FirstAdmin__TelegramUserId` і те, з якого акаунта ви пишете.

Далі мінімальний сценарій, який проходить через усю систему:

1. ⚙️ Адмін → 🏗 Об'єкти → ➕ — створіть об'єкт (назва і код, наприклад `Соняшник` / `SON`).
2. ⚙️ Адмін → 👷 Люди → ➕ — створіть прораба з номером телефону, призначте його на об'єкт.
3. Там же → 🔗 — отримайте посилання-запрошення і надішліть його тій людині (або відкрийте самі з іншого акаунта).
4. Людина відкриває посилання, тисне `/start`, ділиться номером — ви отримуєте «приєднався».
5. Її меню має містити модулі відповідно до ролі.

### 1.2. Група моніторингу

Створіть групу в Telegram, додайте туди бота **адміністратором**, напишіть у групі `/chatid`. Бот відповість
числом (від'ємним). Тепер замініть тимчасове `-1` на нього в `deploy/.env`:

```
Bots__Instances__main__MonitoringChatId=<те число>
```

і перезапустіть. Значення `monitoring.chat_id` у базі береться з `.env` при **кожному** старті, тож нове число
підхопиться само (перевірка: у підсумку старту рядок `monitoring chat <те число>` без попередження, а в ⚙️ Адмін →
Налаштування → `monitoring.chat_id` — те саме число). `/chatid` відповідає тільки адміністраторам — стороння людина
в групі нічого не дізнається.

### 1.3. Зупинити

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.override.yml down
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.override.yml down --volumes   # і стерти дані
```

---

## 2. Підготовка сервера

Сервер з Ubuntu LTS. Один раз.

```bash
# Не під root: створіть користувача і зайдіть ним далі
adduser ibk && usermod -aG sudo ibk
rsync --archive --chown=ibk:ibk ~/.ssh /home/ibk/
```

У `/etc/ssh/sshd_config`: `PermitRootLogin no`, `PasswordAuthentication no` → `systemctl restart ssh`.

```bash
sudo apt-get update && sudo apt-get install -y ufw fail2ban unattended-upgrades
sudo ufw allow OpenSSH && sudo ufw enable
sudo dpkg-reconfigure --priority=low unattended-upgrades
```

Порти 80 і 443 відкривайте **тільки** коли доходите до Mini App (розділ 6). До того система не має нічого на
публічному інтернеті — бот сам ходить до Telegram, а не навпаки.

Docker — за офіційною інструкцією (`docs.docker.com/engine/install/ubuntu`), потім `sudo usermod -aG docker ibk`.

**Перевірте:** `docker run --rm hello-world` під користувачем `ibk`, без sudo.

---

## 3. Перший деплой руками

```bash
sudo mkdir -p /opt/ibk-bots /opt/ibk-bots/secrets
sudo chown -R ibk:ibk /opt/ibk-bots
cd /opt/ibk-bots
```

Покладіть туди чотири речі з репозиторію: `deploy/docker-compose.yml`, `deploy/docker-compose.build.yml`,
`deploy/Caddyfile`, теку `deploy/db/init/`. Найпростіше — клонувати репозиторій у `/opt/ibk-bots/src` (звідти ж
збирається образ, розділ 3.1) і скопіювати:

```bash
git clone https://github.com/Hitklef/construction-site-bot.git /opt/ibk-bots/src
cp /opt/ibk-bots/src/deploy/docker-compose.yml /opt/ibk-bots/
cp /opt/ibk-bots/src/deploy/docker-compose.build.yml /opt/ibk-bots/
cp /opt/ibk-bots/src/deploy/Caddyfile /opt/ibk-bots/
cp -r /opt/ibk-bots/src/deploy/db /opt/ibk-bots/
```

Якщо репозиторій приватний, `git clone` по HTTPS спитає логін і пароль — пароль це **personal access token** GitHub
(Settings → Developer settings → Personal access tokens, право `repo` для classic або `Contents: read` для
fine-grained), не пароль акаунта. Щоб не вводити його щоразу: `git config --global credential.helper store`
перед клонуванням (токен ляже у `~/.git-credentials`, `chmod 600`).

Тепер `.env`. Візьміть **кореневий** `.env.example` (не локальний) і заповніть:

```bash
cp /opt/ibk-bots/src/.env.example /opt/ibk-bots/.env
chmod 600 /opt/ibk-bots/.env
```

Обов'язкове:

| Ключ | Звідки взяти |
|---|---|
| `Bots__Instances__main__Token` | @BotFather, **продакшн**-бот |
| `Bots__Instances__main__MonitoringChatId` | `/chatid` у групі моніторингу (розділ 1.2). Обов'язковий для старту: якщо групи ще немає, поставте `-1`, підніміть бота, отримайте число і замініть |
| `POSTGRES_PASSWORD`, `IBK_DB_OWNER_PASSWORD`, `IBK_DB_RUNTIME_PASSWORD`, `IBK_DB_REPORTS_PASSWORD` | згенеруйте: `openssl rand -base64 24` для кожного |
| `Backup__Key` | `openssl rand -base64 32` — **збережіть окремо від сервера**, без нього бекапи не розшифрувати |
| `Seed__FirstAdmin__FullName`, `Seed__FirstAdmin__Phone`, `Seed__FirstAdmin__TelegramUserId` | ви; усі три разом (id — з @userinfobot) |
| `IBK_IMAGE` | `ibk-bots:local` — образ, який ви зберете на сервері (розділ 3.1); у шаблоні це вже стоїть |

Необов'язкове, але без нього частина можливостей мовчить: `Drive__RootFolderId` (фото залишаються в буфері),
`Ai__OAuthToken` (не працює розпізнавання чеків і накладних).

Паролі бази читаються **лише при створенні тому**. Якщо помилилися і вже запускали — `docker compose down
--volumes` і спочатку, інакше ролі залишаться зі старими паролями.

Google-ключ, якщо він у вас є: `/opt/ibk-bots/secrets/service-account.json`. Compose монтує теку `secrets/`
у контейнер як `/data/secrets` лише для читання, а читає її користувач контейнера з uid 10001 — тому файл має
належати йому:

```bash
sudo chown 10001:10001 /opt/ibk-bots/secrets/service-account.json
sudo chmod 400 /opt/ibk-bots/secrets/service-account.json
```

### 3.1. Образ: зібрати на сервері

Образ збирається на сервері з клону в `/opt/ibk-bots/src`. У `.env` має бути `IBK_IMAGE=ibk-bots:local`, далі:

```bash
cd /opt/ibk-bots
docker compose -f docker-compose.yml -f docker-compose.build.yml build app
```

Збірка триває кілька хвилин (образ SDK, відновлення пакетів, публікація, Tesseract, Node і Claude CLI у рантайм-
шарі). Далі — звичайний запуск нижче: базовий файл сам візьме образ `ibk-bots:local`.

Другий шлях — якщо ви самі публікуєте образ у реєстрі, наприклад у GHCR: поставте його адресу в `IBK_IMAGE` і замість
`build` зробіть `docker compose pull`. Для приватного образу спершу потрібен логін (токен з правом `read:packages`):

```bash
echo <github-token> | docker login ghcr.io -u <github-user> --password-stdin
docker compose pull
```

Запуск (однаковий для обох шляхів):

```bash
cd /opt/ibk-bots
docker compose run --rm app --check-startup   # необов'язково: повний старт без бота, друкує все, крім секретів
docker compose up -d
docker compose logs -f app
```

**Перевірте:**

```bash
docker compose ps                      # обидва сервіси Up, app — healthy
docker compose exec app curl -fsS http://127.0.0.1:8080/readyz && echo OK
```

У логах на старті має бути рядок про модулі:

```
Bot main: enabled, modules [expenses, staffing, materials, office, admin]
```

Якщо якогось модуля в цьому списку немає — його не буде і в меню. Ще там є попередження, якщо якийсь модуль
зібрано в бінарник, але жоден бот його не показує.

Далі повторіть сценарій з розділу 1.1, але на продакшн-боті: `/start`, меню, ⚙️ Адмін, об'єкт, прораб,
запрошення.

---

## 4. Бекапи і відновлення

Нічого вмикати не треба — джоба `backup.daily` йде щоночі о 02:30 за Києвом сама. Щонеділі о 04:00
`backup.weekly_offsite` кладе найсвіжішу зашифровану копію на Google Drive у теку `Backups/` (якщо заданий
`Drive__RootFolderId`). Локально копії лежать 14 днів (`Backup__KeepDays`).

**Перевірте наступного ранку:** у групі моніторингу має бути зелений рядок виду
`ibk-20260923.dump.enc · 3.4 МБ · 12 с`. Якщо там написано `БЕЗ ШИФРУВАННЯ` — ви не задали `Backup__Key`.

```bash
docker compose exec app ls -la /data/backups
```

### Відновлення

Копія зашифрована, і розшифрувати її вміє той самий образ — жодних сторонніх утиліт на сервері не треба.

```bash
cd /opt/ibk-bots

# 1. Розшифрувати. Ключ береться з середовища контейнера — у команді його немає, тож він не лишиться
#    ні в історії оболонки, ні у виводі ps.
docker compose exec app dotnet IBK.Bots.Host.dll --decrypt-backup \
  /data/backups/ibk-20260923.dump.enc /data/backups/restored.dump

# 2. Забрати розшифрований дамп на хост
docker compose cp app:/data/backups/restored.dump ./restored.dump

# 3. Зупинити застосунок, щоб ніхто не писав у базу під час відновлення
docker compose stop app

# 4. Відновити — від імені ibk_owner, власника бази: тоді все відновлене знову належить йому, і права застосунок
#    сам перевидасть на старті. Не від імені postgres: таблиці стали б належати суперкористувачу, і бот після
#    цього не стартує («permission denied for schema core»).
docker compose exec -T db pg_restore --clean --if-exists --no-owner \
  -U ibk_owner -d ibk_bots < ./restored.dump

# 5. Підняти назад і прибрати за собою
docker compose start app
docker compose exec app curl -fsS http://127.0.0.1:8080/readyz && echo OK
rm -f ./restored.dump
docker compose exec app rm -f /data/backups/restored.dump
```

`pg_restore` надрукує кілька рядків `cannot drop inherited constraint "app_log_…_pkey"` (журнал поділений на
частини по днях, і такі ключі прибираються разом з таблицею) або попередження про об'єкти, яких не було що
видаляти, і може завершитися з кодом 1 — це нормально. Значення має остання перевірка: `/readyz` відповів 200, і в ⚙️ Адмін → 👷 Люди видно ваших людей.

Якщо відновлюєтесь із копії, що лежала на Drive, — спершу покладіть її в контейнер:
`docker compose cp ./ibk-20260923.dump.enc app:/data/backups/`.

**Робіть навчальне відновлення раз на місяць**, на тестовому оточенні або на окремій базі. Бекап, який ніколи не
відновлювали, — це не бекап, а надія. Те, що формат відновлюється, перевіряє автотест, але те, що ваша конкретна
копія ціла і ключ у вас є, може перевірити тільки людина.

---

## 5. Оновлення

Міграції застосовуються самі на старті. Вони тільки додають — таблиці, колонки, індекси, обмеження, — і це
перевіряє тест: міграція, що видаляє, перейменовує чи переписує збережене, його не пройде. Тому попередній образ
працює на новішій схемі — на цьому тримається відкат нижче. Як ще бережуться дані під час оновлення — 5.1.

Сервер ви оновлюєте руками: push у репозиторій нічого не збирає й не розгортає. Тести теж не запускаються самі, тож
перед оновленням проженіть їх у себе (README, розділ «Build and test»).

**Підготовка.** Бот весь цей час працює на старому образі. Виконуйте від імені користувача, якому належить
`/opt/ibk-bots`. У `.env` має бути `IBK_IMAGE=ibk-bots:local`, інакше блок одразу зупиниться.

```bash
cd /opt/ibk-bots
( set -e   # перша ж помилка зупиняє весь блок
  grep -x 'IBK_IMAGE=ibk-bots:local' .env

  # 1. Образ, який працює зараз, лишити для відкату
  docker tag "$(docker inspect -f '{{.Image}}' "$(docker compose ps -q app)")" ibk-bots:previous

  # 2. Новий код і файли стека з нього
  git -C src pull
  cp src/deploy/docker-compose.yml src/deploy/docker-compose.build.yml src/deploy/Caddyfile .
  cp -r src/deploy/db .

  # 3. Новий образ
  docker compose -f docker-compose.yml -f docker-compose.build.yml build app

  # 4. Копія бази — до того, як новий образ щось змігрує; лишаються 10 останніх
  umask 077
  mkdir -p .deploy/backups/production
  dump=.deploy/backups/production/$(date -u +%Y%m%d-%H%M%S).dump
  docker compose exec -T db sh -c 'pg_dump -U "$POSTGRES_USER" --format=custom "$POSTGRES_DB"' > "$dump.part"
  mv "$dump.part" "$dump"
  find .deploy/backups/production -name '*.dump' | sort -r | tail -n +11 | xargs -r rm
  ls -lh .deploy/backups/production )
```

**Перевірте:** останнім на екрані є перелік копій бази, і найновіша не порожня. Якщо переліку немає, блок зупинився на
помилці, яка вище: виправте її й запустіть блок ще раз. Бот тим часом далі працює на старому образі.

**Перемикання.** Міграції виконує новий образ, поки старий бот ще працює. Якщо вони впадуть, `up -d` не запуститься, і
працюватиме далі старий бот:

```bash
docker compose run --rm --no-deps app --migrate-only && docker compose up -d
```

Новий контейнер піднімається кілька секунд. Повідомлення за цей час Telegram притримує, і бот відповідає на них після
старту, якщо в `.env` немає `Bots__Defaults__Polling__DropPendingUpdatesOnStart=true`.

**Перевірте:**

```bash
docker compose ps                      # app — healthy
docker compose exec app curl -fsS http://127.0.0.1:8080/readyz && echo OK
```

**Відкат**, якщо нова версія не піднялася або працює не так. Зробіть його до нової спроби оновлення: підготовка лишає
для відкату той образ, який працює зараз, навіть якщо він зіпсований. Базу чіпати не треба: попередній образ працює й
на новішій схемі. Якщо ж зіпсовано самі дані — 5.1.

```bash
cd /opt/ibk-bots
docker tag ibk-bots:previous ibk-bots:local && docker compose up -d
```

Після відкату — ті самі дві перевірки. Коли нова версія працює, `docker image prune -f` прибере старі образи без тегу
(кожен важить понад гігабайт); `ibk-bots:previous` лишиться.

Номера версії образ, зібраний на сервері, не має: у «❓ Як користуватись» бот показує `local` і час свого запуску. Який
код зібрано, видно з `git -C /opt/ibk-bots/src log -1 --oneline`.

### 5.1. Дані під час оновлення

* **База живе в томі `pg-data`**, не в образі: розгортання, відкат і `docker compose up -d` міняють тільки
  контейнер застосунку. Стерти базу може лише `docker compose down -v` (`-v` видаляє томи) — не виконуйте її ні
  руками, ні в скриптах. Звичайний `docker compose down` дані лишає.
* **Міграції тільки додають** — це тест, а не домовленість (розділ 5). Якщо колись треба щось прибрати, це два
  релізи: спершу нове поруч зі старим, і лише в наступному, окремо переглянуте, прибирається старе.
* **Міграція, що впала посередині, не лишає по собі нічого**: кожна йде однією транзакцією (і це теж
  перевіряється тестом). А що міграції йдуть до перемикання, старий бот тим часом далі працює на незміненій базі, і
  оновлення просто зупиняється з причиною на екрані.
* **Перед кожним оновленням — копія бази** в `/opt/ibk-bots/.deploy/backups/production/`: її робить крок 4 на початку
  розділу 5. Лишаються 10 останніх, читати копію може лише той, хто її зробив (і root). Вона для випадку, коли
  міграція пройшла, а з даними після нової версії щось не так.
* **Нічний зашифрований бекап** (розділ 4) іде як і раніше. Копія перед оновленням його не замінює: вона не
  зашифрована і лежить на тому самому сервері.

Повернути базу до стану перед останнім оновленням — **усе, що записали після нього, зникне**:

```bash
cd /opt/ibk-bots
ls -t .deploy/backups/production/ | head -3   # найновіша — знята перед останнім оновленням

# 1. Якщо винна нова версія — спершу попередній образ; інакше наступний старт знову застосує її міграцію.
docker tag ibk-bots:previous ibk-bots:local && docker compose up -d

# 2. Застосунок зупинити, базу відновити цілою — таблиці, власників і права, як було.
docker compose stop app
docker compose exec -T db sh -c 'pg_restore -U "$POSTGRES_USER" --clean --if-exists --create -d postgres' \
  < .deploy/backups/production/<файл>.dump

# 3. Підняти і перевірити
docker compose start app
docker compose exec app curl -fsS http://127.0.0.1:8080/readyz && echo OK
```

`--create` відтворює саму базу з цієї копії — тож таблиці, які встигла додати новіша версія, теж зникають, і
наступне оновлення застосує її міграції наново, як уперше.

---

## 6. Mini App (коли буде домен)

Потрібні дві речі: A-запис домену на IP сервера (його робить той, хто керує доменом) і одна команда на сервері.
Порядок не має значення — команду можна виконати до того, як запис з'явиться.

**На сервері, під root:**

```bash
cd /opt/ibk-bots/src && git pull
bash /opt/ibk-bots/src/deploy/miniapp-enable.sh bot.example.com you@example.com
```

Скрипт робить усе, що раніше робилося руками, і його можна запускати скільки завгодно разів — повторний запуск
нічого не ламає, а лише показує, де все стоїть:

1. відкриває 80 і 443 у `ufw` (Caddy потрібні обидва: 80 — щоб отримати сертифікат, 443 — для самого застосунку);
2. записує в `/opt/ibk-bots/.env` чотири рядки: `DOMAIN=bot.example.com`, `ACME_EMAIL=you@example.com`,
   `MiniApp__BaseUrl=https://bot.example.com` і `COMPOSE_PROFILES=web`. Останній — те, що тримає Caddy у стеку:
   кожне оновлення закінчується звичайним `docker compose up -d`, а compose читає `COMPOSE_PROFILES` із `.env`,
   тож Caddy переживає кожне оновлення. Якби профіль вмикався лише ключем `--profile web` у команді, наступне
   оновлення підняло б стек без нього;
3. `docker compose up -d` — стартує Caddy, бот перезапускається з адресою (кілька секунд, як при деплої);
4. чекає, поки бот відповість на `/readyz`, і показує, чи домен уже вказує на цей сервер і чи відповідає
   `https://bot.example.com/app`.

Друге й третє з'являються в чаті одразу: кнопки розділів адмінки («📋 Усі …», «➕ …») і кнопки звітів будуються з
`MiniApp__BaseUrl` (кнопки меню 📊 біля поля вводу з 2026-10-06 немає — кожна сторінка відкривається зі свого
розділу). Поки A-запису нема, вони відкривають порожню сторінку з помилкою з'єднання — це нормально і минає само
собою.

**Коли A-запис з'явиться**, Caddy візьме сертифікат сам: він пробує знову й знову, з дедалі більшими
проміжками (спочатку хвилини, далі до шести годин), тож за кілька годин усе запрацює без жодної дії на сервері.
Щоб не чекати — запустіть скрипт ще раз, уже без аргументів: побачивши, що домен вказує сюди, а HTTPS ще не
відповідає, він перезапустить Caddy, і той попросить сертифікат негайно:

```bash
bash /opt/ibk-bots/src/deploy/miniapp-enable.sh
```

Він же й перевіряє результат: `https://bot.example.com/app` → **401** — це правильно, сторінки відкриваються
тільки з Telegram. Руками те саме: `curl -I https://bot.example.com/app` → 401, а
`curl -I https://bot.example.com/healthz` → 404 (назовні здоров'я не показуємо). Чи вже є запис, видно з будь-якої
машини: `nslookup bot.example.com` має показати IP сервера.

Якщо щось не так — `docker compose logs caddy` у `/opt/ibk-bots`: там видно, чи дійшов Caddy до Let's Encrypt і що
той відповів.

Без `MiniApp__BaseUrl` система працює як раніше — сторінки обслуговуються всередині, але в чаті немає кнопок,
які їх відкривають.

**Зміна `Caddyfile` доходить до Caddy лише з новим контейнером.** Кожне оновлення кладе новий `Caddyfile`, але Caddy,
що вже працює, читає той файл, з яким стартував. Якщо в оновленні змінився `deploy/Caddyfile` (так було 2026-10-06: з
журналу доступу прибрано квиток, з яким відкриваються сторінки з кнопок розділів), після оновлення один раз:

```bash
cd /opt/ibk-bots && docker compose up -d --force-recreate caddy
```

Сертифікат лежить у томі `caddy-data` і переживає це; Mini App недоступний кілька секунд, бот — ні.

---

## 7. Коли щось не працює

**Збірка образу на сервері падає на `A compatible .NET SDK was not found`.** Образ збирається тим SDK, що є в
базовому образі `mcr.microsoft.com/dotnet/sdk:10.0`; `global.json` у збірку навмисно не потрапляє. Якщо помилка
все ж про версію SDK — оновіть базовий образ (`docker pull mcr.microsoft.com/dotnet/sdk:10.0`) і зберіть знову.

**Збірка падає на `NETSDK1004`/`project.assets.json`.** У `Dockerfile` не вистачає `COPY` для якогось нового
проєкту — тест `DockerfileTests` у репозиторії ловить це; додайте рядок за зразком сусідніх.

**Контейнер перезапускається по колу.** `docker compose logs app --tail 50`. Host на старті називає кожен
відсутній ключ конфігурації і виходить з кодом 1 — прочитайте цей рядок, він прямо каже, чого бракує.

**`/readyz` не стає 200.** З увімкненим ботом `/readyz` чекає на першу відповідь від Telegram. Найчастіше —
неправильний токен або немає мережі до `api.telegram.org`.

**Бот мовчить на `/start`.** Подивіться `docker compose logs app | grep -i conflict` — можливо, той самий токен
опитує ще хтось. Якщо токен раніше отримував оновлення вебхуком, бот знімає вебхук сам перед першим опитуванням і пише
про це в лог (`the token still had a webhook`); якщо не зняв — один раз руками:
`printf 'url = "https://api.telegram.org/bot%s/deleteWebhook"\n' "$TOKEN" | curl -s --config -` (так токен не видно у списку процесів), після чого `getWebhookInfo` має показати порожній `url`.

**У меню немає ⚙️ Адмін.** Ви не той, кого посіяно першим адміністратором, або модуль `admin` не в списку
модулів бота — перевірте рядок `Bot main: ... modules [...]` у логах старту.

**Помилка з кодом на екрані.** Це код інциденту (`AD-3F7K`). ⚙️ Адмін → 📜 Логи → 🔎 За кодом — введіть його і
побачите весь ланцюг.

**Немає місця на диску.** Джоба `storage.check` щогодини попереджає в моніторинг. Найбільше займають буфер фото
(`/data/inbox`, чиститься сама через `files.buffer_keep_days`) і бекапи (`/data/backups`, живуть
`Backup__KeepDays`).

**Перевірити конфігурацію, нічого не запускаючи:**

```bash
docker compose run --rm app --check-startup
```

Це проганяє повний старт на випадковому порту: міграції, гранти, модулі, `/healthz`, `/readyz` — і друкує все,
крім секретів.

---

## 8. Чекліст перед запуском

- [ ] Локально стек піднявся, `/healthz` і `/readyz` віддають 200
- [ ] Тестовий бот у Telegram: `/start`, меню, ⚙️ Адмін на місці
- [ ] Група моніторингу створена, `/chatid` дав число, воно в `.env`
- [ ] Сервер: не-root користувач, SSH тільки за ключем, `ufw` увімкнено
- [ ] `/opt/ibk-bots/.env` заповнений, `chmod 600`, `Backup__Key` збережений **окремо від сервера**
- [ ] `docker compose ps` — обидва сервіси Up, app healthy
- [ ] У логах старту всі п'ять модулів у списку бота
- [ ] Перший адміністратор бачить ⚙️ Адмін
- [ ] Об'єкти заведені, прорабів запрошено, відомості ресурсів завантажені
- [ ] Наступного ранку в моніторингу є зелений рядок бекапу
- [ ] Навчальне відновлення пройдено хоча б раз
