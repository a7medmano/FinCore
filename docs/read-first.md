# اقرا ده الأول — FinCore

ده ملف واحد بدل عشرة. اقراه في ربع ساعة، ولو عايز تفتح المشروع على جهازك ابدأ من «شغّله عندك».

---

## ١. المشروع ده بيعمل إيه في جملة

API مالي: عميل بيفتح محفظة، بتحوّل فلوس لمحفظة تانية، وكل حركة بتتسجل قيد مزدوج في دفتر —
مدين ودائن مجموعهم متساوي — والرصيد اللي بيتعرض هو نتيجة القيود دي، مش رقم بيتكتب بالإيد.

**اللينك الشغّال:** https://fincore.tryasp.net — والتوثيق التفاعلي: https://fincore.tryasp.net/scalar/v1

## ٢. المشكلة اللي بيحلها (وهي اللي هتتكلم عنها في المقابلة)

أي نظام فلوس بيموت من حاجتين تافهين:

1. **تحديث ضايع:** طلبين بيقروا رصيد ١٠٠٠ في نفس اللحظة، الاتنين يشوفوا إن ٨٠٠ متاحين، الاتنين
   يكتبوا ٢٠٠. النتيجة: ٨٠٠ جنيه اتخلقوا من الهوا.
2. **خصم مزدوج:** العميل بيستنى رد، مفيش رد، يعيد الطلب. يدفع مرتين.

المشروع ده بيحل الاتنين في المكان الوحيد اللي ينفع فيه الحل: قاعدة البيانات.

## ٣. الأربع قواعد اللي الدفتر بيحترمها

1. **كل قيد متوازن.** مدين = دائن، وإلا القيد ما يتكتبش. الفحص في الدومين قبل ما القاعدة تشوفه.
2. **كل تغيير في رصيد له سطور تشرحه.** الرصيد مخزّن كـ«كاش» للدفتر، وبيتكتب في نفس الـtransaction
   مع السطور. وفيه endpoint بيرجع يحسب كل رصيد من السطور ويقول فيه انحراف ولا لأ.
3. **الرصيد ما ينزلش تحت الصفر.** في الدومين، وكمان `CHECK` على الجدول.
4. **مفيش حاجة بتتحرك مرتين.** `Idempotency-Key` إجباري على التحويل، فريد لكل مستخدم، وإعادة نفس
   الطلب بترجع نفس القيد بـ200 مش خصم تاني.

## ٤. إزاي بيتعامل مع التوازي (الجزء المهم)

التحويل بيمسك صفوف الحسابين بـ`SELECT … FOR UPDATE` **بترتيب Id ثابت**، وبعد كده يقرا الرصيد.
الترتيب الثابت هو اللي بيمنع الـdeadlock: تحويلين في اتجاهين متعاكسين بياخدوا نفس الأقفال بنفس
الترتيب، فبيصطفوا ورا بعض بدل ما يتعلقوا.

**الدليل:** اختبار بيلقي ٣٠ تحويل متوازي على محفظة فيها ١٠٠٠، كل واحد ١٠٠ — بينجح ١٠ بالظبط،
و٢٠ بيترفضوا بـ`insufficient-funds`، والرصيد النهائي ٠ و١٠٠٠. واختبار تاني: ٣٠ إيداع متوازي
على نفس المحفظة، الرصيد النهائي ٣٠٠٠ بالظبط.

## ٥. الفلوس أعداد صحيحة

كل مبلغ `long` بالوحدة الصغرى (قرش/سنت). `125000` = ١٢٥٠٫٠٠ جنيه. مفيش `decimal` ولا `float` في
أي مكان. العميل بيعمل حساباته على الأعداد الصحيحة، والنص المنسّق (`balance`) للعرض بس.

## ٦. شغّله عندك

```bash
git clone https://github.com/a7medmano/FinCore.git
cd FinCore
cp .env.example .env          # املأ كلمات السر ومفتاح التوقيع
docker compose up --build
```

الـAPI على http://localhost:5080، والتوثيق على `/scalar/v1`. على التشغيل بيتطبق الـmigrations
ويتعمل seed لحسابات النظام + عميل تجريبي.

من غير Docker:

```bash
export ConnectionStrings__Default="Host=localhost;Port=5432;Database=fincore;Username=…;Password=…"
export Jwt__SigningKey="$(openssl rand -base64 48)"
export Sandbox__Secret="local-dev-secret"
dotnet run --project src/FinCore.Api
```

## ٧. الاختبارات

```bash
dotnet test tests/FinCore.Tests -c Release --filter Category=Unit          # ٤٨
TEST_DATABASE_CONNECTION="Host=…;Database=postgres;Username=…;Password=…" \
  dotnet test tests/FinCore.Tests -c Release --filter Category=Integration  # ٢٤
```

اختبارات التكامل بتعمل قاعدة بيانات خاصة بيها، بتطبق الـmigrations الحقيقية، وبتشيلها بعدين.
لو `TEST_DATABASE_CONNECTION` مش متظبط، بتتخطى نفسها بدل ما تنجح على الفاضي.

## ٨. خمس أوامر تعرض بيهم المشروع في دقيقتين

```bash
B=https://fincore.tryasp.net

# ١) صحة النظام وقاعدة البيانات
curl -s $B/health/ready

# ٢) سجّل دخول واحصل على توكن
TOKEN=$(curl -s -X POST $B/api/v1/auth/login -H 'Content-Type: application/json' \
  -d '{"email":"demo@fincore.dev","password":"…"}' | jq -r .accessToken)

# ٣) محافظك
curl -s $B/api/v1/accounts -H "Authorization: Bearer $TOKEN"

# ٤) تحويل ١٠٠ جنيه (لاحظ الـIdempotency-Key)
curl -s -X POST $B/api/v1/transfers -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' -H 'Idempotency-Key: demo-1' \
  -d '{"fromAccountId":"…","toAccountId":"…","amountMinor":10000,"currency":"EGP"}'

# ٥) الدفتر متوازن؟ (بصلاحية أدمن)
curl -s $B/api/v1/admin/ledger/integrity -H "Authorization: Bearer $ADMIN"
```

الأخير بيرجع `isConsistent: true` و`sumOfAllBalancesMinor: 0` — يعني مجموع كل الأرصدة في النظام
صفر، وده اللي بيخلي الدفتر مزدوج فعلًا.

## ٩. فين كل حاجة

```
src/FinCore.Domain            القواعد: Account, JournalEntry, LedgerLine, Money — من غير أي framework
src/FinCore.Infrastructure    EF Core والموديل والأمان
src/FinCore.Api               الـendpoints والخدمات (LedgerService هو اللي بيحرّك الفلوس)
src/FinCore.Migrations.PostgreSql   تاريخ السكيما
tests/FinCore.Tests           وحدة + تكامل
docs/architecture.md          القرارات والمقايضات (اقرا D4 وD5 الأول)
docs/api-contract.md          كل endpoint وكل كود خطأ
docs/security-review.md       اللي اتفحص واللي بره النطاق
```

## ١٠. لو حد سألك في مقابلة

- **«إزاي بتضمن إن الرصيد صح؟»** الرصيد كاش للدفتر، بيتكتب في نفس الـtransaction مع السطور، وفيه
  endpoint بيرجع يحسبه من السطور ويقارن. ولو حصل انحراف بيقولك أنهي حساب.
- **«والتوازي؟»** `SELECT … FOR UPDATE` بترتيب Id ثابت + `Version` كـconcurrency token. والدليل
  اختبار ٣٠ تحويل متوازي.
- **«ولو العميل أعاد الطلب؟»** `Idempotency-Key` بفهرس فريد على (المستخدم، المفتاح)، والإعادة
  بترجع نفس القيد ٢٠٠، ونفس المفتاح بجسم مختلف ٤٠٩.
- **«ليه مش microservices؟»** لأن المشكلة هنا معاملة واحدة على قاعدة واحدة. التقسيم بيستبدل ضمان
  ACID بـsaga عشان مشروع ليه كاتب واحد.
- **«إيه اللي مش موجود؟»** KYC، ومدفوعات حقيقية، وتعدد المستأجرين. مذكورين صريحين في
  `security-review.md` قسم ١٠ — الأمانة في ده أقوى من ادعاء إن كل حاجة موجودة.
