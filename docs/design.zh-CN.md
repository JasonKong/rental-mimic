# rental-mimic 设计方案

更新于 2026-12-08 · 英文版：[design.md](design.md)（两版不一致时以英文版为准）

状态：M1（基础设施与分店）、M2（设备目录）、M3（可用性）、M4（客户与定价）、M5（订单）、M6（加固与演示）、M7（性能与维护）、M8（调拨与部分归还）、M9（价格扩展）和 M10（用户与实时）已完成，见 [M1](reports/M1.zh-CN.md)、[M2](reports/M2.zh-CN.md)、[M3](reports/M3.zh-CN.md)、[M4](reports/M4.zh-CN.md)、[M5](reports/M5.zh-CN.md)、[M6](reports/M6.zh-CN.md)、[M7](reports/M7.zh-CN.md)、[M8](reports/M8.zh-CN.md)、[M9](reports/M9.zh-CN.md) 和 [M10](reports/M10.zh-CN.md) 的交付报告。

## 概述

rental-mimic 是一个简化的设备租赁公司后台系统，包括分店、设备目录、可用性、价格和订单，使用者是分店员工和经理。它是一个练习 React、ASP.NET Core 和 SQL Server 的项目。范围刻意控制得很小，难点则是特意挑选的：并发下的时间段可用性、必须分毫不差的计价引擎、订单状态机，以及时区。

公司、分店、产品、客户和价格全部是虚构的，没有任何内容来自真实的租赁企业。

**目标**

- 员工能从头到尾完整使用：找设备、报价、预订、出租、归还、结单。
- 并发下保持正确：同一台设备绝不会被重复预订，重试的请求绝不会生成第二张订单。
- 业务规则写成纯函数式代码，并有大量测试。
- 前后端之间有类型化的契约，由 OpenAPI 生成。
- 从一个全新的 clone 出发，用 Docker、.NET 和 Node 就能在本地跑起来。

**不做的事**

- 会计，以及真正的资金流动。发票和订单的结算随 M16 加入；在那之前它们是非目标。
- 送货和运输调度。
- 手机 App。公开网站（前台）从 M11 起开始做；在那之前它也是不做的事。
- 对接真实的外部系统。
- 多租户和微服务。M6 构建容器镜像；部署到云服务在 M14 中做了规划，目前暂停。

**设计原则**

- 模块化单体：一个 API 进程、一个数据库，模块之间边界清晰。
- 纯核心：重叠检查、计价和订单状态机的所有输入（包括当前时间）都通过参数传入，不做任何 IO。
- 由数据库守住不变量：并发规则靠锁和约束来保证，而不是指望两个请求永远碰不到一起。
- 分店时间就是业务时间：日期、营业时间和计费天数都按分店自己的时区计算。
- 小步纵向切片：每个里程碑都同时交付数据库、API、界面和测试。

## 术语表

| 术语 | 含义 |
| --- | --- |
| 区域（Region） | 一组分店，使用同一种货币和同一个税率 |
| 分店（Branch） | 存放设备、服务客户的网点；有时区、营业时间和停业日 |
| 分类（Category） | 两级的产品分组，例如 土方设备 > 小型挖掘机 |
| 产品（Product） | 可出租的型号，例如“1.7 吨小型挖掘机”。价格挂在产品上 |
| 设备（Asset） | 某个产品的一台实物，有资产编号和序列号，属于某一家分店 |
| 占用（Booking） | 设备被占用的一段时间：暂留、订单或维护 |
| 暂留（Hold） | 短时占用（15 分钟），员工填写订单期间先把设备留住 |
| 周转时间（Turnaround） | 设备归还后要等多久才能再次出租，用于清洁和检查 |
| 价格表（Price list） | 某个区域（或默认）按产品列出的租金标准，从某一天起生效 |
| 计费天数（Chargeable days） | 按宽限和取整规则算出的计费天数 |
| 订单（Order） | 客户的一次租赁：若干产品行和一段租期，状态从报价一路走到结单 |
| 分店看板（Branch board） | 分店当天的取货、到期归还、逾期未还和冲突一览 |
| 调拨（Transfer） | 把设备从一家分店调到另一家；从发出起占用设备，直到它们被接收 |
| 客户登录（Customer login） | 客户自己登录前台的账号（M12）：一个邮箱和一个密码，邮箱确认后绑定到一个账户客户；它碰不到后台的任何东西 |
| 购物车（Cart） | 客户登录在下单前选好的分店、时段和产品（M13）；每一行把它的设备占住 15 分钟 |
| 在线订单（Online order） | 客户在前台下的订单（M13），`Source = Online`；员工像处理其他订单一样处理它 |
| 押金（Deposit） | 在线订单下单时在线支付的那部分总额（M14），用 Stripe 测试模式；其余在分店支付 |
| 红字发票 | 收回发票所开金额全部或一部分的单据（M21）；发票本身永不改变 |
| 补开单 | 给少开了钱的发票追加费用，或收回一张红字发票的单据（M22） |

## 架构

```mermaid
flowchart LR
    UI[React SPA] -->|/api, cookie auth| HOST
    SF[Next.js storefront] -->|/api/public, /api/shop| HOST
    subgraph HOST[ASP.NET Core API]
      direction TB
      OR[Orders] --> AV[Availability]
      OR --> PR[Pricing]
      OR --> CU[Customers]
      OR --> CAT
      TR[Transfers] --> AV
      TR --> CAT
      TR --> BR
      PR --> CU
      PR --> BR[Branches]
      PR --> CAT
      AV --> CAT[Catalogue]
      AV --> BR
      CAT --> BR
      AU[Auth] --> BR
      SH[Shop] --> CAT
      SH --> BR
      SH --> CU
      SH --> OR
      SH --> AV
      SH --> PR
      SH --> PY[Payments]
      PY --> OR
    end
    HOST --> DB[(SQL Server)]
```

Auth 模块包含登录、用户、双因素登录和审计日志（M10）。实时看板的 hub 不属于任何模块：它只转告哪些分店的看板变了（M10）。

前台（M11）是面向公众的第二个网页应用：Next.js 在服务器上用 API 的公开端点渲染页面，这些端点属于 Shop 模块。缓存的页面过期时，API 也会通知前台。从 M12 起，Shop 模块还负责客户自己的登录和账户（`/api/shop`），用一个任何员工端点都不接受的独立 cookie。从 M13 起，它还负责购物车和客户的订单，并和员工端点一样通过 Orders 模块的 `IOrderBooking` 下单。从 M14 起，Payments 模块通过一个支付网关（Stripe 测试模式或一个假网关）收取在线订单的押金，并接收支付服务的 webhook；它通过 `IOrderBooking` 取消未付款的订单，并退还它们的押金。

开发时由 Vite 提供前端页面，并把 `/api` 代理到后端，浏览器看到的是同一个源。M6 的容器里则由 API 自己提供打包好的前端。两种情况都不需要 CORS，登录 Cookie 也始终是第一方 Cookie。

**模块规则**

- 每个模块是 `backend/src/RentalMimic.Api/Modules/<Module>/` 下的一个文件夹，里面放它的接口端点、实体、EF Core 配置、服务和纯逻辑。
- 上图的箭头是唯一允许的依赖方向。模块之间通过对方公开的服务接口调用（`IBranchCalendar`、`IAvailabilityService`、`IPriceCalculator`、`IAssetRepairs` 等）。
- 整个应用只有一个 `DbContext`，每个模块只配置自己的实体。查询时可以直接读其他模块的表；写入一律经过拥有该数据的模块。
- 纯逻辑放在不依赖 `DbContext`、`HttpContext` 和时钟的类里：`BookingOverlap`、`PriceCalculator`、`OrderStateMachine`。需要当前时间的代码从 `TimeProvider` 获取。

## 技术栈

| 方面 | 选择 | 说明 |
| --- | --- | --- |
| 后端 | .NET 10（LTS），ASP.NET Core Minimal API | 每个模块用 `MapGroup` 分组端点 |
| 数据 | EF Core 10，容器里的 SQL Server 2022 Developer 版 | 迁移文件放在仓库里；用 `rowversion` 做并发控制 |
| 认证 | ASP.NET Core Identity，Cookie 认证 | 角色加分店范围，基于资源的授权 |
| API 契约 | 内置的 OpenAPI 文档生成；开发环境用 Scalar 界面 | 文档在构建时生成并提交到仓库 |
| 校验 | FluentValidation；错误以 ProblemDetails 返回 | |
| 日志 | 内置日志；M6 加 OpenTelemetry 链路追踪与指标 | 配置了端点时经 OTLP 发出；本地用 Aspire dashboard 查看 |
| 前端 | React 19、TypeScript、Vite、pnpm、Node 24 | |
| UI 组件库 | Ant Design | 表格、表单和日期选择器很适合后台界面 |
| 服务端数据 | TanStack Query | 由 orval 根据 OpenAPI 文档生成 hooks 和类型 |
| 路由 | React Router | 筛选条件和分页放在 URL 里 |
| 后端测试 | 基于 Microsoft.Testing.Platform 的 xUnit v3、FsCheck、Testcontainers（SQL Server）、Respawn、`FakeTimeProvider` | 由 `global.json` 选择测试运行器 |
| 前端测试 | Vitest、React Testing Library、MSW | |
| 端到端测试 | Playwright（M6） | |
| 前台 | Next.js 16（App Router）、TypeScript、Tailwind CSS v4（M11） | 服务器渲染的公开页面；它的客户端也由 orval 生成 |
| 支付 | Stripe 的 .NET 库和 Stripe 托管的 Checkout，测试模式（M14） | 开发、CI 和端到端测试用假网关 |
| CI | GitHub Actions | |

## 仓库结构

```
rental-mimic/
├── backend/
│   ├── RentalMimic.slnx
│   ├── src/RentalMimic.Api/
│   │   ├── Program.cs
│   │   ├── Infrastructure/        # DbContext, auth, errors, idempotency, OpenAPI
│   │   └── Modules/
│   │       ├── Branches/
│   │       ├── Catalogue/
│   │       ├── Availability/
│   │       ├── Customers/
│   │       ├── Pricing/
│   │       ├── Orders/
│   │       ├── Transfers/
│   │       ├── LiveBoard/
│   │       └── Shop/
│   └── tests/
│       ├── RentalMimic.UnitTests/         # pure logic, no database
│       └── RentalMimic.IntegrationTests/  # the API against SQL Server in a container
├── frontend/
│   └── src/
│       ├── api/                   # generated by orval, never edited by hand
│       ├── app/                   # shell, routing, auth, layout
│       └── features/<module>/     # pages and components per module
├── storefront/                    # the public website, Next.js (M11)
│   └── src/
│       ├── api/                   # generated by orval, never edited by hand
│       └── app/                   # routes: pages, metadata, the revalidate hook
├── openapi/rental-mimic.json      # generated from the API at build time
├── compose.yaml                   # SQL Server for development
├── global.json                    # pins the .NET SDK and the test runner
├── docs/
└── .github/workflows/ci.yml
```

## 约定

### 标识

表使用 `int` 自增主键。人要阅读和输入的东西有自己的唯一编码：`Branch.Code`（`AKL01`）、`Asset.AssetTag`（`EXC-0042`）、`Order.Number`（`AKL01-000123`）。URL 里的主键靠授权来保护，而不是靠难以猜测。

### 金额

- C# 用 `decimal`。SQL Server 里租金标准用 `decimal(19,4)`，订单上的金额用 `decimal(19,2)`。绝不用 `float` 或 `double`。
- JSON 里金额写成 `{ "amount": "123.45", "currency": "NZD" }`，金额用字符串，这样 JavaScript 永远不会把它变成浮点数。前端只显示金额，从不计算金额。
- 舍入方式要显式写明：用 `MidpointRounding.AwayFromZero` 保留 2 位小数，而且只在计价规则指明的步骤舍入。.NET 默认是银行家舍入，不符合这里的规则。

### 时间

- 时间点以 UTC 存成 `datetimeoffset`，传输时用带偏移量的 ISO 8601。
- 每家分店都有一个 IANA 时区（`Pacific/Auckland`、`Australia/Sydney`）。营业时间、停业日、“今天”和计费天数都按分店的时区计算。
- 界面按分店的时区显示时间，而不是浏览器的时区：奥克兰的经理查看悉尼分店时，看到的是悉尼时间，并标出时区。
- 日历日期（停业日、报价有效期）用 `DateOnly`，传输格式为 `yyyy-MM-dd`。
- 不存在的本地时间（夏令时开始时跳过的那一小时）直接拒绝；有歧义的本地时间（夏令时结束时重复的那一小时）取较早的偏移量。两种情况都有单元测试。
- 代码从 `TimeProvider` 获取时间；测试使用 `FakeTimeProvider`。唯一的例外是 Identity 的账户锁定，它读取系统时钟。

### 错误

所有错误都是 RFC 9457 ProblemDetails 响应，并多带一个 `code`：

| 状态码 | `code` | 何时出现 |
| --- | --- | --- |
| 400 | `BAD_REQUEST` | 请求无法读取：JSON 格式错误、缺少字段、契约不允许 `null` 的地方出现了 `null`、未知的枚举名，查询参数类型不对，或 `Idempotency-Key` 不是 1 到 100 个可见 ASCII 字符 |
| 400 | `VALIDATION_FAILED` | 字段错误放在 `errors` 里，按 camelCase 字段路径分组 |
| 400 | `TOKEN_INVALID` | 前台账户邮件（M12）里的链接已过期、已用过、不正确，或者对应的客户登录不能使用它 |
| 401 | `UNAUTHENTICATED` | 没有有效的登录会话 |
| 401 | `INVALID_CREDENTIALS` | 登录失败：邮箱不存在、密码错误或账户被锁定，三者的回应完全相同 |
| 403 | `FORBIDDEN` | 用户能看到这个资源，但无权执行这个操作 |
| 404 | `NOT_FOUND` | 不存在，或者超出用户的权限范围（见“授权”） |
| 405 | `METHOD_NOT_ALLOWED` | 路由存在，但不支持这个方法 |
| 409 | `NOT_AVAILABLE` | 所请求的时间段内空闲设备不够；`free` 给出空闲数量，订单的情况下 `productId` 指出是哪一行 |
| 409 | `INVALID_TRANSITION` | 订单或设备的当前状态不允许这个操作 |
| 409 | `CONFLICT` | 这个修改与其他记录冲突：分类下仍有子分类或产品，维护占用覆盖的设备在该时间段已被占用，两个修改同时作用于同一批记录，或者同一个 `Idempotency-Key` 的上一个请求还没执行完 |
| 412 | `STALE_VERSION` | `If-Match` 与当前版本不一致，或者别人的保存抢先了一步 |
| 415 | `UNSUPPORTED_MEDIA_TYPE` | 请求体不是 JSON |
| 422 | `NO_PRICE` | 没有适用的价格表，默认价格表的货币与区域不同，或者适用的价格表里没有某个产品的租金标准 |
| 422 | `IDEMPOTENCY_KEY_REUSED` | 同一个 `Idempotency-Key` 配了不同的请求：方法、路径、查询参数或请求体不同 |
| 428 | `VERSION_REQUIRED` | 更新请求没有带 `If-Match` |
| 429 | `TOO_MANY_REQUESTS` | 同一地址登录尝试过多；`Retry-After` 说明多久后可以再试 |
| 503 | `PAYMENT_UNAVAILABLE` | 连不上支付服务（M14）；什么都没改 |
| 500 | `INTERNAL_ERROR` | 任何意料之外的错误；不返回异常细节 |

前端只有一个统一的错误处理器：把 `errors` 映射到表单字段上，其余的以通知显示。遇到 401 `UNAUTHENTICATED` 时，用户会被带到登录页，登录后回到原来的页面。

### 并发

可修改的记录（分店、产品、设备、客户、价格表、订单）都带 `rowversion`。API 同时以 `ETag` 响应头和 `version` 字段（base64）返回它，更新和订单操作必须在 `If-Match` 里以强标签（`"<version>"`）带回来。检查针对刚加载的记录进行，而在加载和保存之间插进来的保存由 EF Core 的并发检查拦住；两种情况都返回 412。设备分配使用数据库锁（见 M3）。

### 幂等

创建占用、创建订单、或推进订单状态的请求，都接受可选的 `Idempotency-Key` 请求头：1 到 100 个可见 ASCII 字符，按原样精确比较。这个机制在 M3 以端点过滤器（`WithIdempotency<TRequest>()`）的形式实现一次，M5 复用。

- 过滤器在校验之后运行，所以没通过校验的请求不会占用它的 key。不带这个请求头的请求照常执行。
- 用方法、路径、查询参数和请求体的 SHA-256 哈希来识别一个请求。请求体按端点读到的内容计算哈希，所以 JSON 的排版不影响结果。
- 第一个请求在执行前先插入记录来占住 key；两个同时到达的请求由（用户，key）上的唯一索引决定谁先。key 只属于发送它的用户。
- 同一个请求重复发送时，不再执行，直接返回保存的状态码、内容类型和响应体，并带上 `Idempotent-Replayed: true` 响应头。其他响应头不保存。同一个 key 配不同的请求返回 422 `IDEMPOTENCY_KEY_REUSED`；第一个请求还在执行时的重复请求返回 409 `CONFLICT`。
- 500 以下的响应（包括客户端错误）都会保存。5xx 或异常会删除记录，这样可以用同一个 key 重新发送请求。如果一个 key 的请求执行超过一分钟，就认为它已被放弃（服务器在请求中途停了），可以重新占用。
- 记录保留 24 小时。一个后台服务每小时删除过期的记录。

### 授权

| 角色 | 范围 | 权限 |
| --- | --- | --- |
| Admin | 全部分店 | 一切操作，包括区域、分店、设备目录和价格表 |
| RegionManager | 所在区域的分店 | 营业时间和停业日、设备状态、维护占用、暂留和订单 |
| Staff | 所属分店 | 暂留和订单；可以查看所有分店、设备目录、可用性和价格 |

- 授权检查基于资源（用 `IAuthorizationService` 加上资源所属的分店），每个端点都要检查，并有测试覆盖。
- 超出用户范围的订单返回 404，不暴露它是否存在。分店和设备目录对所有已登录用户可见；在自己范围之外修改它们返回 403。
- 登录 Cookie 设为 `HttpOnly`、`Secure` 和 `SameSite=Strict`，API 只接受 JSON 请求体，所以其他网站上的表单无法调用它。开发环境和演示容器中 Cookie 不设 `Secure`，因为它们在 localhost 上走的是普通 HTTP。
- Cookie 是会话 Cookie，有效期 10 小时，滑动续期。密码至少 10 个字符，须含大写字母、小写字母和数字。连续 5 次密码错误，账户锁定 5 分钟。
- 每个客户端地址每分钟最多尝试登录 10 次（M6）；超出的返回 429 `TOO_MANY_REQUESTS`。账户锁定防的是猜一个账户的密码，限流减缓的是在多个账户上猜。地址取自连接本身，因为前面没有代理。
- 每个响应都带安全响应头（M6）：内容安全策略只允许应用自己的脚本、样式、图片、字体和 API，并禁止被嵌入框架；`X-Content-Type-Options: nosniff`、`X-Frame-Options: DENY`、`Referrer-Policy: no-referrer`、同源的 opener 和资源策略，以及关闭摄像头、麦克风、定位、支付和 USB 的权限策略。样式允许内联，因为 Ant Design 在运行时把样式写入页面。Scalar 只在开发环境提供，不加内容安全策略。
- 除非端点明确放开（登录、登出、健康检查），每个端点都要求已登录。没有对应端点的路径也一样，所以登录前访问未知路径得到的是 401，而不是 404。
- 授权策略有 `admin`、`manage-branch`、`manage-region` 和 `work-at-branch`。它们背后的范围规则集中在一个纯类 `BranchScopeRules` 里，用户的角色、所属分店和区域作为 Cookie 的声明（claim）传递。

### 审计

用一个 `SaveChanges` 拦截器自动填写 `CreatedAt`、`CreatedBy`、`UpdatedAt` 和 `UpdatedBy`。订单另外保留一份只追加的事件记录（M5）。对用户及其访问权限的改动，以及每次登录，都写入一份只能插入的审计日志（M10）。

### API 契约

API 项目在构建时写出 `openapi/rental-mimic.json`，orval 再把它转换成 `frontend/src/api/` 下的 TypeScript 类型和 TanStack Query hooks。两者都提交到仓库。CI 会重新生成并在有任何差异时失败，所以后端改动如果破坏了前端，构建就会失败。

文档列出每个端点可能返回的所有状态码及其 ProblemDetails（包括 `code`）、`ETag` 响应头和 `If-Match` 参数。开发环境中 API 在 `/openapi/v1.json` 提供这份文档，Scalar 界面在 `/scalar`。生成的 hooks 都调用同一个手写函数 `frontend/src/app/http.ts`：它带上 Cookie，出错时抛出携带 problem 的 `ApiError`。

列表接受 `page`（从 1 开始）和 `pageSize`（1 到 100，默认 20）；超出范围的值会被截到边界，而不是报错。返回 `{ items, page, pageSize, total }`。

### 测试

- 单元测试用表格驱动的用例覆盖纯逻辑，计价另外有基于性质的测试（property test）。
- 集成测试把真实的 API（`WebApplicationFactory`）跑在 Testcontainers 启动的 SQL Server 上：每次测试运行一个容器，迁移只执行一次，测试之间用 Respawn 清空数据。每个端点都有一个成功用例，以及它的授权失败用例。
- 前端组件测试用 MSW 模拟 API 响应。没有对应 handler 的请求，以及任何 `console.error`（React 和 Ant Design 会在这里报告误用和已弃用的属性），都会让测试失败。
- 端到端测试用 Playwright 跑整套系统（M6）：应用镜像使用自己的数据库和固定的时钟。
- 依赖当前时间的测试要自己设定时间。

### 种子数据

用确定性的种子程序（`dotnet run -- seed`）生成开发和演示用的虚构公司。少量精选的数据（M1 的区域、分店和用户）逐条写出；从 M2 起的大批量数据由 Bogus 用固定的随机种子生成。种子程序只补上缺少的记录（按代码或邮箱匹配），已有记录保持原样，所以再运行一次不会改变任何东西。种子程序只在 Development 环境运行。每个里程碑都会扩充它。

## M1 基础与分店

**目标**：搭出一副“能走路的骨架”，各层全部连通并有测试，再在上面做分店管理。

**范围**

- 解决方案和各个项目、包含 SQL Server 的 `compose.yaml`、CI。
- 基础设施：EF Core 和迁移、ProblemDetails、OpenAPI 生成、orval、审计拦截器、`TimeProvider`。
- 用 ASP.NET Core Identity 登录（Cookie），角色和所属分店，预置用户。
- 区域、分店、营业时间和停业日。

**数据**

| 表 | 列 |
| --- | --- |
| Regions | Id, Code, Name, Currency（`NZD` 或 `AUD`）, TaxRate |
| Branches | Id, RegionId, Code, Name, TimeZoneId, AddressLine, City, Postcode, Phone, IsActive, RowVersion |
| BranchOpeningHours | BranchId, DayOfWeek, OpensAt, ClosesAt（没有记录表示当天不营业） |
| BranchClosures | Id, BranchId, Date, Reason |
| Users, Roles, UserRoles | Identity 的表，已改名；Users 增加 DisplayName、HomeBranchId 和 RegionId。Identity 的其他表（UserClaims、UserLogins、UserTokens、RoleClaims）存在但不使用 |

**API**

- `POST /api/auth/login`、`POST /api/auth/logout`、`GET /api/auth/me`：基于 `SignInManager` 的轻量端点。没有公开注册。
- `GET /api/regions`（附带每个区域的分店数）、`GET /api/regions/{id}`、`POST /api/regions`、`PUT /api/regions/{id}`。
- `GET /api/branches?regionId&q&active&page&pageSize`、`GET /api/branches/{id}`、`POST /api/branches`、`PUT /api/branches/{id}`。
- `GET /api/branches/{id}/opening-hours`，以及一次更新整周的 `PUT`。
- `GET /api/branches/{id}/closures`、`POST`，以及 `DELETE /api/branches/{id}/closures/{closureId}`。
- `POST /api/regions/{id}/closures`：给区域内每家分店添加同一个停业日，用于公共假日。当天已有停业记录的分店保留原记录；响应列出新增的停业日和被跳过的分店。
- `GET /api/branches/{id}/calendar?from&to`：每个日期是否营业、营业时间和停业原因；范围为 1 到 366 天。M3 和 M5 通过 `IBranchCalendar` 使用它。

**规则**

- 分店编码唯一，并匹配 `^[A-Z]{3}[0-9]{2}$`。区域编码唯一，为三个大写字母。两者创建后都不能修改，因为订单号里包含分店编码。
- `TimeZoneId` 必须是 `TimeZoneInfo` 能识别的 IANA 名称，大小写完全一致。不接受 Windows 时区名。
- 税率是 0 到 0.9999 之间的小数，最多四位小数。
- 营业时间：`OpensAt < ClosesAt`，精确到整分钟，每天只有一个时段。
- 每家分店每个日期最多一条停业记录。
- 重复的编码或停业日期属于字段错误（400 `VALIDATION_FAILED`），这样表单可以显示在对应字段上。每项检查背后都有唯一索引；如果两个请求同时通过了检查，后到的一个会得到同样的回应。
- 从 M3 起，有未来占用的分店不能停用。

**界面**

- 登录页；带侧边栏、显示当前用户和角色的应用框架。
- 分店列表：搜索、按区域筛选、分页，全部保存在 URL 里。
- 分店表单：基本信息、时区选择器、一周营业时间表格。
- 每家分店的停业日：列表、添加一条、或给整个区域添加。
- 403 和 404 页面，以及全局错误提示。

**种子数据**：四个区域（North、Central、South 用 NZD、税率 15 %；Australia 用 AUD、税率 10 %），七家分店（Auckland、Hamilton、Wellington、Palmerston North、Christchurch、Dunedin、Sydney），工作日和周六的营业时间，每个区域几个停业日；用户包括一名管理员、每个区域一名区域经理、每家分店一名员工。开发环境的密码放在 `appsettings.Development.json` 里，演示容器的密码放在 `compose.yaml` 里。

**测试**

- 每条校验规则；日历端点跨越停业日和周末的情况。
- 授权矩阵：每个角色对每个写端点。
- 过期的 `If-Match` 返回 412。
- 前端：分店表单校验，以及服务端错误映射到字段。

**完成标准**

- 从全新 clone 出发：`docker compose up -d --wait`、`dotnet run -- seed`、`dotnet run`、`pnpm dev`，然后用每个预置角色登录，能做该角色允许的事，且仅限于此。
- OpenAPI 文档和生成的客户端已提交，CI 会检查它们是否最新。
- CI 全绿：构建、单元测试和集成测试，以及前端的 lint、类型检查、测试和构建。

## M2 设备目录

**目标**：产品，以及产品背后的每一台实物设备。

**数据**

| 表 | 列 |
| --- | --- |
| Categories | Id, ParentId（顶层为 null）, Name, SortOrder |
| Products | Id, CategoryId, Sku, Name, Description, Specs（JSON）, TurnaroundMinutes, IsActive, RowVersion |
| Assets | Id, ProductId, BranchId, AssetTag, SerialNumber, Status（`InService`、`UnderRepair`、`Retired`）, AcquiredOn, RowVersion |
| AssetStatusChanges | Id, AssetId, FromStatus, ToStatus, Reason, At, By |

索引按列表查询设计。产品按 (Name, Sku) 和 (CategoryId, Name, Sku) 建索引，默认排序的一页按索引顺序读取，不必先把所有匹配项排序。设备按标签、按 (ProductId, BranchId, Status)（用于库存，M3 起也用于可用性）以及按 (BranchId, Status, AssetTag)（用于分店的设备列表）建索引。

**API**

- `GET /api/categories` 返回分类树：顶层分类及其子分类，先按排序值再按名称排列，每个都带产品数量。`GET /api/categories/{id}` 返回单个分类。管理员可以新建分类（`POST`：名称和可选的顶层父分类）、改名和移动分类（`PUT`：名称，以及在同一父分类下的位置），以及删除分类（`DELETE`：只能删除没有子分类也没有产品的分类，否则返回 409 `CONFLICT`）。分类不能更换父分类。
- `GET /api/products?q&categoryId&active&sort&page&pageSize`、`GET /api/products/{id}`、`POST`、`PUT`。`q` 匹配 SKU 或名称的一部分；顶层的 `categoryId` 包括它的子分类；`sort` 是 `name`（默认）、`-name`、`sku` 或 `-sku`。列表里的每个产品都带有它未报废设备的数量。
- `GET /api/products/{id}/stock`：持有该产品设备的每家分店，按状态分别计数。
- `GET /api/assets?productId&branchId&status&q&page&pageSize`、`GET /api/assets/{id}`、`POST`、`PUT`。`q` 匹配资产编号或序列号的一部分，列表按资产编号排序。管理员可以添加设备（`POST`：资产编号、产品、分店、序列号和购入日期；新设备的状态是在用）和更正设备信息（`PUT`，带 `If-Match`：只能改序列号和购入日期）。
- `POST /api/assets/{id}/status`：新状态、原因和 `If-Match`；管理员可以改任何设备，区域经理只能改本区域的设备。状态修改和对应的 `AssetStatusChanges` 记录一起保存。`GET /api/assets/{id}/status-changes` 返回状态历史，最新的在前，并注明每次是谁修改的。从 M20 起它只能把设备改为 `Retired`：进入维修和回来都通过维修来完成。

**规则**

- 分类只有两级，产品挂在第二级分类下。分类名称在同一父分类下唯一，不区分大小写。
- `Sku` 和 `AssetTag` 唯一。资产编号匹配 `^[A-Z]{3}-[0-9]{4}$`。
- SKU 最多 20 个字符，由大写字母和数字组成，中间可以用单个连字符分隔（`EXC-17`）。与分店代码和资产编号不同，SKU 可以修改。一个产品最多有 20 条规格，每条是一个名称（在该产品内唯一，不区分大小写）和一个值。周转时间为 0 到 10,080 分钟（一周），从 M7 起数据库也用检查约束保证这一点：分店看板依赖它。
- `Retired` 是终态（409 `INVALID_TRANSITION`），而且状态修改必须真的改变状态（否则返回字段错误）。
- 从 M5 起，归还时损坏的设备通过 `IAssetRepairs` 转为 `UnderRepair`，状态修改记录里写明订单号并附上备注。已在维修或已报废的设备保持不变。从 M20 起，同一调用还会为它打开一次维修。
- 设备的购入日期不能晚于其所在分店时区的今天。
- 设备所属分店在创建时确定。设备通过调拨（M8）在分店之间移动。
- 从 M5 起，正在出租中的设备不能改状态。

**界面**

- 目录浏览：分类树加产品表格，服务端搜索、排序和分页，搜索框防抖，状态保存在 URL 里。
- 产品页：基本信息、规格，以及按分店分组的设备和各状态数量。
- 设备列表和表单；带原因的状态变更对话框；状态历史。

**种子数据**：12 个分类（四个顶级分类，各有两个子分类），60 个产品，按通用设备的系列和几种规格生成，其中两个停用；600 台设备按权重分布在各分店。约每 25 台设备中有一台在维修中，每 100 台中有一台已报废，每台都有把它置于该状态的状态变更记录。

**测试**：搜索、分页和排序；唯一性；状态规则；授权（区域经理只能修改本区域设备的状态）。

**完成标准**：目录界面在种子数据下正常工作；列表查询走索引，查看一次执行计划并写进 pull request；CI 全绿。

## M3 可用性

**目标**：回答“我能租到几台、在哪里、什么时候”，并且绝不把同一台设备订两次。

**数据**

| 表 | 列 |
| --- | --- |
| Bookings | Id, GroupId, AssetId, Kind（`Hold`、`Order`、`Maintenance`，以及从 M8 起的 `Transfer`）, StartAt, EndAt, BlockedUntil, Status（`Active`、`Released`）, ExpiresAt（暂留）, OrderLineId（订单）, Note，以及审计列（释放占用、在实际归还时结束订单的占用，以及把调拨的占用移到实际发出或接收的时间，是占用仅有的更新） |
| IdempotencyRecords | Id, UserId, Key, RequestHash, StatusCode（请求执行期间为 0）, ContentType, ResponseBody, CreatedAt |

同一个请求创建的占用共用一个 `GroupId`，它是按时间排序的 GUID。索引：`Bookings (AssetId, StartAt) INCLUDE (BlockedUntil, ExpiresAt)`，并以 `Status = 'Active'` 过滤；查询里的状态要写成字面量，因为参数无法匹配过滤索引。另一个按 `ExpiresAt` 的过滤索引用来找出已过期的有效暂留。检查约束保证 `EndAt > StartAt`、`BlockedUntil >= EndAt`，并且只有暂留、且所有暂留都设置了 `ExpiresAt`。

**规则**

1. 时间段是左闭右开的 `[StartAt, EndAt)`：10:00 结束的占用和 10:00 开始的占用不重叠。
2. `BlockedUntil = EndAt + 产品的周转时间`。同一台设备的两条占用在 `a.StartAt < b.BlockedUntil AND b.StartAt < a.BlockedUntil` 时冲突。
3. 占用的状态为 `Active` 时有效；如果是暂留，还要求 `ExpiresAt` 在未来。过期的暂留立即不再计入；后台服务每分钟把它们标记为 `Released`。
4. 设备在该分店、状态为 `InService`、且没有冲突的有效占用时，才可以分配。
5. 暂留和订单占用的开始和结束时间，必须落在分店营业日的营业时间内（用 M1 的日历判断）：开始时间从开门到关门之前，结束时间从开门到关门为止。中间的日子可以不营业，所以周末租用可以从周五到周一。维护占用可以是任何时间；订单的占用在归还时结束于实际归还时间，不论那是什么时候。
6. 请求里带的是分店当地的日期时间，精确到分钟，不带时区偏移（`2027-03-01T08:00`）。API 按分店时区转换，并应用“约定”里的夏令时规则。响应里的时刻带有分店在该时刻的偏移。暂留、订单或维护占用的开始时间不能早于当前这一分钟，也不能晚于 365 天之后，时长最多 365 天。
7. 分配时先挑调用者优先要的空闲设备：修改订单时优先原来的设备，确认报价时优先所转换暂留的设备。其余的按最优分配挑选，围绕这段租期的空闲时段最短的设备在前，见 M8 一节；M8 之前按资产编号顺序挑。
8. 暂留持续 15 分钟，可以提前释放。

**并发下的分配**

在一个事务里完成，并通过 EF Core 的执行策略运行，遇到死锁会自动重试：

1. 锁住候选设备：`SELECT Id FROM Assets WITH (UPDLOCK, ROWLOCK) WHERE ProductId = @productId AND BranchId = @branchId AND Status = 'InService' ORDER BY Id`。
2. 找出其中没有冲突有效占用的设备；从 M8 起，再为最优分配读取空闲设备在这段租期前后的有效占用（第 7 条）。
3. 如果数量不够，回滚并返回 409 `NOT_AVAILABLE`，同时告知空闲数量。
4. 否则插入占用记录并提交。

同一分店同一产品的所有分配请求都会在第 1 步排队，所以两个请求永远不可能拿到同一台设备。其他产品或其他分店的请求不受影响。如果保存占用记录失败，这些记录会从变更跟踪器里移除，这样重试时从干净的状态开始。

`IAvailabilityService` 是这个模块给其他模块用的接口：

- `HoldAsync` 在自己的事务里放置暂留，通过执行策略运行。
- `AllocateAsync` 在调用方的事务里执行第 1 到第 4 步，但不提交。M5 的订单用它在同一个事务里分配设备并保存订单。它可以只分配调用方优先要的设备，出租时换机就是这样。
- `BlockAsync` 为维护占用选定的设备。它用同样的方式加锁，所以同一台设备的维护占用和暂留不可能同时成功。维护占用没有周转时间；只要有一台设备存在冲突的有效占用，就会被拒绝。
- `CountAsync` 像 `GET /api/availability` 一样统计在役和空闲的设备数，并可把指定的占用当作已释放，比如正在编辑的订单的占用。
- `ReleaseAsync` 释放一个分组里所有有效的占用，`ReleaseBookingsAsync` 释放指定的占用，比如一张订单的。
- `EndBookingsAsync` 让指定的占用在订单的实际归还时间结束，可早于或晚于计划，并保留下单时的周转时间。到那时还没开始的占用直接释放。

**API**

这些查询对所有已登录用户开放。一台设备在某个时间段算作空闲，条件是它在该分店在用，并且没有任何有效占用与这个时间段加上产品周转时间冲突，判断方式与分配相同。时间段按规则 6 使用分店当地时间，可以是过去的时间。查询把占用状态写成字面量，每台设备在占用索引上做一次查找（seek）。

- `GET /api/availability?branchId&productId&from&to`：在用设备数、空闲设备数，以及按编号排序的空闲设备 ID，时间段最长 365 天。
- `GET /api/availability/search?branchId&categoryId&q&from&to&page&pageSize`：按名称排序的在售产品，每个都带在用和空闲数量，用一条查询完成。顶级分类包含它的子分类。
- `GET /api/availability/nearby?productId&branchId&from&to`：同一区域其他营业中分店的数量，空闲多的在前，用于所选分店没货的时候。
- `GET /api/availability/calendar?branchId&productId&month=2027-03`：当前的在用设备数，以及每个日期分店是否营业、当天整个营业时间都空闲的设备数。停业日没有空闲数量。
- `GET /api/availability/timeline?branchId&productId&from&to`：最长 31 天，给出产品的周转时间，以及每台未报废的设备（按编号排序）和它在这个范围内的有效占用（占用时段或周转时间落在范围内的）。
- `POST /api/availability/holds`（带 `Idempotency-Key`）：一个分店、一个产品、1 到 20 台，以及分店当地的开始和结束时间。
  - 成功时返回 201（不带 `Location` 响应头），内容是分组 ID、时间、过期时间和暂留的设备。
  - 空闲设备不够时返回 409 `NOT_AVAILABLE`。
  - 员工可以在所属分店暂留，区域经理在所在区域，管理员在任何分店；其他人返回 403。
- `DELETE /api/availability/holds/{groupId}` 提前释放暂留，权限同上，返回 204。释放已过期或已释放的暂留不会改变任何东西；分组不存在时返回 404。
- `POST /api/availability/maintenance`（带 `Idempotency-Key`）：同一分店的 1 到 20 台设备、分店当地的开始和结束时间，以及最多 200 字符的说明。
  - 时间段可以是任何时间，不管是否营业。已报废的设备不能占用。
  - 成功时返回 201，内容是分组 ID、时间、说明和设备。
  - 只要有设备在这个时间段内（包括周转时间）已被占用，就返回 409 `CONFLICT`，并在 `detail` 里列出被占用的编号。
  - 区域经理可以占用所在区域的设备，管理员可以占用任何设备。
- `DELETE /api/availability/maintenance/{groupId}` 结束一个维护占用，权限同上，返回 204 或 404。

**界面**

“可用性”下有三个视图，每个视图顶部都可以切换；日历和时间轴之间切换时保留所选分店和产品。所有选择都保存在 URL 里，分店本地时间按 API 接受的格式输入。

- 可用性查询：分店、按分店时间的日期时间范围、分类或关键字；选一级分类时包含其子分类。结果显示空闲数和总数，按全部空闲、部分空闲或没有空闲着色，并链接到该产品的日历和时间轴；没货时提供“查看附近分店”。默认是用户所属分店、明天 08:00 到 17:00。
- 产品日历：月视图，周一在前，每天按当天全部营业时间内都空闲的数量着色，并显示营业时间或休息原因。点某一天打开从那天开始的时间轴。
- 时间轴：一行一台设备，一条色块一个占用（暂留、订单、维护，周转时间用阴影表示），显示某分店某产品一到两周的情况。每天按分店当地的零点定位，所以夏令时切换那天的 23 小时和 25 小时都按实际长度画出。色块的标签写明类型、时间、周转时间和过期时间。
- 管理员和分店所在区域的区域经理使用的维护占用对话框，从时间轴打开；他们也可以点维护色块、确认后删除这个维护占用。对话框会发送 `Idempotency-Key`：没收到响应时用同一个键重发，API 一旦有响应就换一个新键，这样修改后的请求不会被当成重复使用的键而被拒绝。

**测试**

- 单元测试：重叠判断表格，覆盖首尾相接、周转时间、包含、完全相同的时间段，并拒绝长度为零的时间段；新西兰两次夏令时切换时的转换；营业时间检查。
- 集成测试：暂留按可用性成功或失败；过期的暂留不再计入；重复请求返回同一个暂留；同一个 key 配不同请求内容返回 422。
- 并发测试：50 个并行请求抢最后一台空闲设备，恰好 1 个返回 201、49 个返回 409，数据库里这台设备只有一条有效占用。同一分店两个不同产品的暂留都能成功。
- 日历和搜索查询走占用表的索引，查看一次执行计划并写进 pull request。

**种子数据**：约每 20 台在用设备中有一台带维护占用，按分店时间从第一天 08:00 到最后一天 17:00（一到三天），开始于种子运行后 1 到 28 天。按设备编号匹配：有过维护占用的设备不会再加，与其他占用冲突的时间段会跳过。

**完成标准**：并发测试在 CI 里连续 10 次运行都通过；上面每条规则都有点名引用它的测试；CI 全绿。

## M4 客户与价格

**目标**：对任意产品、租期和客户给出精确的价格，并展示计算过程。

**数据**

| 表 | 列 |
| --- | --- |
| Customers | Id, Code, Name, Type（`WalkIn`、`Account`）, DiscountPercent, Email, Phone, IsActive, RowVersion |
| PriceLists | Id, Name, RegionId（默认价格表为 null）, Currency, ValidFrom, RowVersion |
| PriceRates | PriceListId, ProductId, HalfDayRate（可选）, DayRate, WeekRate, MonthRate, MinimumCharge |

所有租金标准和金额都不含税。

**客户**

客户属于整个公司，而不属于某家分店：

- 所有已登录用户都可以查找、添加和修改客户。只有管理员可以给出或修改折扣：其他人新建折扣不为 0 的客户，或者在更新时改变已保存的折扣，会得到 403。
- `Code` 是 `CUS-` 加上补足五位的 ID，例如 `CUS-00042`，ID 更长时位数随之增加。它由数据库计算。
- 散客需要电话号码，没有折扣。账户客户需要邮箱，折扣可以是 0 到 50%，精确到百分之一。数据库里的检查约束也保证折扣规则。
- 客户不会被删除。停用的客户保留历史记录，但不能用于新订单（M5）。

**价格表**

- 所有已登录用户都可以查看价格表；只有管理员可以新建和修改。
- 价格表属于一个区域；没有区域的是默认价格表。区域价格表的货币就是该区域的货币。
- 每个区域，以及默认价格，在同一个 `ValidFrom` 日期最多只有一张价格表。(RegionId, ValidFrom) 上的唯一索引保证这一点，没有区域的价格表也一样。
- 价格表创建后，区域和货币不能再改。新版本是一份 `ValidFrom` 更晚的副本；旧版本保留，以便解释之前的报价。
- 租金标准精确到分，最多 9,999,999.99。日租、周租和月租大于 0。半日租金可以没有；有的话要大于 0，且不超过日租。最低收费大于等于 0。数据库里的检查约束也保证这些规则。
- JSON 里的租金标准是不带货币的金额字符串，例如 `"180.00"`：货币在价格表上只写一次。
- `GET /api/price-lists/{id}` 为每个启用的产品，以及价格表仍有定价的每个停用产品，各返回一行。价格表没有定价的产品，租金标准为 null。
- 保存租金标准时一次替换全部：没有发送的产品会失去它们的租金标准。它需要 `If-Match`，并让价格表得到新的版本。

**选择价格表**

给定分店和取货日期，使用该区域 `ValidFrom` 不晚于该日期的最新价格表。如果该区域没有，就用同样方法选默认价格表。价格表的货币必须与其区域的货币一致，所以澳大利亚区域需要自己的价格表。所选价格表里没有某产品的租金标准时，该产品无法计价：422 `NO_PRICE`。

取货日期是分店当地的日期。只有货币与区域一致的区域价格表才算数，所以区域的货币改变后，它原来的价格表就不再适用。默认价格表只在货币与区域一致时适用；否则同样没有价格。

**计费时长**

按分店当地的挂钟时间计算，所以跨越夏令时切换的一天仍然算一天：

1. 时长 = 当地归还时间 − 当地取货时间。
2. 减去 60 分钟宽限期。
3. 如果剩余不超过 4 小时，且产品设有半日价，按半日计。
4. 否则计费天数 = 剩余时长按 24 小时向上取整，至少 1 天。

**租金**

`n` 个计费天数的租金，是按天（1）、按周（7）、按月（28）组合中最便宜的一种。一周或一个月可以覆盖比剩余天数更多的天数：

```
cost[0] = 0
cost[n] = min(cost[n - 1] + DayRate,
              cost[max(0, n - 7)] + WeekRate,
              cost[max(0, n - 28)] + MonthRate)
```

例如日租 180、周租 720、月租 2,160：3 天 540；5 天 720（一周比 5 × 180 = 900 便宜）；9 天 1,080（一周加 2 天）；30 天 2,520（一个月加 2 天）。明细会记录用了哪些单位，例如 `1 × week, 2 × day`。两种组合费用相同时，单位少的胜出，再相同时取较小的单位：按这些租金标准，4 天是 `1 × week`，21 天是 `1 × month`。

**合计**

1. 行毛额 = 租金 × 数量，但不低于 MinimumCharge × 数量。半日租用时，租金取 HalfDayRate；一天的费用更低时，取一天的费用（M9）。
2. 行折扣 = 行毛额 × 客户折扣百分比，舍入到分。
3. 行净额 = 行毛额 − 行折扣。
4. 小计 = 各行净额之和。税额 = 小计 × 区域税率，舍入到分。总额 = 小计 + 税额。

只在第 2 步和第 4 步舍入。

**纯计算器**

`PriceCalculator.Calculate(PricingInput) → PriceQuote`。输入包括当地取货和归还时间、各行（每行带产品的租金标准和数量）、折扣和税率；不访问数据库，也不读时钟。价格表和客户由单独的加载器解析：`IPricingService.QuoteAsync`，M5 的订单也使用它。它返回报价，以及所用的分店、客户、价格表、每个产品的租金标准、折扣和税率，以便订单保存它们。

每行有自己的计费时长，因为只有带半日租金的产品才能按半天计费。报价包括每行的计费时长、所用单位、一台的租金、是否用了最低收费、毛额、折扣和净额，以及整张报价的毛额、折扣、小计、税和总计。

**API**

- `GET /api/customers?q&type&active&sort&page&pageSize`、`POST`、`GET /api/customers/{id}`、带 `If-Match` 的 `PUT`。`q` 匹配代码、名称、邮箱或电话的一部分；`sort` 是 `name`（默认）、`-name`、`code` 或 `-code`。
- `GET /api/price-lists`（默认价格表在前，然后按区域名称，新版本在前）、`POST`、`GET /api/price-lists/{id}`、修改名称和 `ValidFrom` 的 `PUT`，`PUT /api/price-lists/{id}/rates` 一次更新全部租金标准，`POST /api/price-lists/{id}/copy` 以更晚的 `ValidFrom` 开始一个新版本。修改需要管理员；`PUT` 需要 `If-Match`。
- `POST /api/pricing/quote`：返回带明细的 `PriceQuote`，不保存任何数据。请求包括分店、可选的客户、按分店当地时间给出的 `pickupAt` 和 `returnAt`（整分钟，相隔最多 365 天），以及 1 到 50 行，每行一个产品和 1 到 20 台，同一产品只出现一次。分店、客户和产品必须存在并且启用。所有已登录用户都可以在任何分店获取报价。响应里所有金额都是货币对象，时间是带分店偏移的时刻。
- `POST /api/pricing/adjust-rates`：价格表编辑器的“+x %”。它接收 -50 到 100 之间、精确到百分之一的百分比和租金标准，返回每个租金标准 × (1 + x / 100)，用 `MidpointRounding.AwayFromZero` 舍入到分。它不保存任何数据，需要管理员。

**界面**

- **客户**：
  - 列表可以按代码、名称、邮箱和电话搜索，按类型和状态筛选，按代码或名称排序，并且分页，这些都保存在 URL 里。
  - 同一个表单用来新建和修改客户，保存时带 `If-Match`。
  - 所有人都能看到折扣，只有管理员能修改。管理员把账户客户改成散客时，折扣会清零。
- **价格表**：
  - 按 API 的顺序列出所有价格表。管理员通过复制一张价格表来建立新版本。
  - 编辑器只给管理员用，是一个产品 × 租金标准的表格：
    - 改动过的单元格高亮，但换一种写法输入相同金额（例如把 `168.00` 写成 `168`）不算改动。
    - “+x %”通过 API 调整选中的产品。
    - 保存时带 `If-Match`，一次替换全部租金标准。所有租金标准都为空的产品不再定价。
    - API 返回的字段错误显示在对应的单元格上。
  - 其他人只能查看租金标准。
- **报价计算器**：
  - 输入：分店、按分店时钟的租期、可选的客户，以及产品和数量，全部保存在 URL 里。
  - 输出，与员工在订单上看到的完全一样：
    - 使用的价格表；
    - 每行的计费时长、计费单位、租金和最低收费、折扣和净额；
    - 合计。
  - 所有金额都按 API 返回的原样显示。`NO_PRICE` 会显示原因。

**测试**

- 每条规则都有表格驱动的用例，包括上面的例子、跨夏令时切换的周末、正好 60 分钟的宽限边界、半日边界、最低收费，以及折扣在半分处的舍入。
- 性质测试（FsCheck）：租期更长的租金绝不会更便宜；租金绝不超过 天数 × DayRate；任何金额都不为负。
- 价格表选择：区域表与默认表、`ValidFrom` 边界、货币不一致被拒绝。
- 授权：只有管理员能编辑价格表，所有已登录用户都能获取报价。

**种子数据**：48 个虚构客户。24 个是散客，名字由 Bogus 生成。24 个是账户客户，名字取自普通词汇和本地树种，从不用地名；其中 15 个有 5% 到 20% 的折扣。两类客户各有一个停用。四张价格表：

- 默认 NZD 价格表和澳大利亚价格表，都从 2026 年 1 月 1 日开始；
- North 自己的价格表，同一天开始，比默认价格表高 5%；
- North 从 2027 年 7 月 1 日开始的下一个版本，再高 3%，不含停用的产品。

Central 和 South 使用默认价格表。产品的日租由它的子分类和规格决定。周租是四天的日租，月租是十二天。日租不超过 150 的产品有日租 60% 的半日租金，日租低于 80 的产品最低收费 40。客户按名称匹配，价格表按区域和开始日期匹配。

**完成标准**：每条规则都有点名引用它的测试；性质测试在 CI 里运行；计算器页面显示的数字与 API 一致。

## M5 订单

**目标**：在前面几个模块之上，完成从报价到结单的整个租赁流程。

**数据**

| 表 | 列 |
| --- | --- |
| Orders | Id, Number, BranchId, CustomerId, Status, PickupAt, ReturnAt, PickupDate, ReturnDate, ActualPickupAt, ActualReturnAt, QuoteValidUntil, PriceListId, Currency, DiscountPercent, TaxRate, Gross, Discount, Subtotal, Tax, Total, Notes, RowVersion, 审计列 |
| OrderLines | Id, OrderId, ProductId, Quantity, RatesSnapshot（JSON）, IsHalfDay, ChargeableDays, Breakdown（JSON）, Gross, Discount, Net |
| OrderLineAssets | Id, OrderLineId, AssetId, BookingId, PickedUpAt, ReturnedAt, ReturnCondition, ReturnNote |
| OrderEvents | Id, OrderId, Type, FromStatus, ToStatus, At, By, Data（JSON）；只插入 |

订单号来自 SQL Server 的 `SEQUENCE`，格式为 `<BranchCode>-<000000>`；被回滚的事务取走的号码不会再用，所以号码可能有空缺。

- `PickupDate` 和 `ReturnDate` 是计划时间在分店当地的日期，供订单列表筛选和分店看板使用。
- 订单保存上一次计价所用的一切：价格表、客户折扣、地区税率，以及每一行的租金标准。归还时按这些给实际租期计价。
- 检查约束守住数据库能看到的规则：状态名称；实际时间只出现在记录它们的状态里，且归还晚于取货；金额能对上；数量为 1 到 20；每个产品一行；存 JSON 的地方必须是 JSON；已归还的设备带有状况。
- 事件只插入：保存对事件的修改或删除会在到达数据库之前抛出异常。

**状态机**

```mermaid
stateDiagram-v2
    [*] --> Quote
    Quote --> Quote: edit
    Quote --> Reserved: confirm
    Quote --> Cancelled: cancel
    Reserved --> Reserved: edit
    Reserved --> OnRent: check out
    Reserved --> Cancelled: cancel
    OnRent --> Returned: check in
    Returned --> Closed: close
```

| 操作 | 状态变化 | 规则 |
| --- | --- | --- |
| create（创建） | → Quote | 按当前价格表计价；不占用库存；有效期到 14 天后（分店当地日期） |
| confirm（确认） | Quote → Reserved | 报价仍在有效期内，且取货日期还没过（分店当地）。按当前价格表重新计价并保存租金标准快照，然后在一个事务里为每一行分配设备。调用者在该分店为订单产品放的暂留会被转换：先释放，再优先分配其设备。如果某一行分不到设备，返回 409 `NOT_AVAILABLE`，订单仍是报价，暂留保持原样 |
| edit（修改） | Quote → Quote | 按当前价格表重新计价；有效期重新算 14 天。过期的报价通过修改来重新计价 |
| edit（修改） | Reserved → Reserved | 按当前价格表重新计价；订单交还设备后重新分配，优先原来的设备，都在一个事务里；任何一行分配不到则什么都不变 |
| check out（出租） | Reserved → OnRent | 不早于取货日期（分店当地）。员工提交每台出租设备的编号，每台一次；编号去掉首尾空格并按大写读取。与分配的编号相同即确认该设备。不同的编号表示换成那台设备，它必须是同一产品、在本分店、在用，并在订单租期内空闲；在维修或已报废的设备必须换掉。记录实际取货时间 |
| check in（归还） | OnRent → Returned | 每台设备一次，附上状况；损坏的设备需要备注，并转为 `UnderRepair`。记录实际归还时间，它必须晚于出租时间。按租金标准快照，从实际取货到实际归还重新计价。每个占用都在实际归还时间结束。从 M8 起，一次归还可以只收回部分设备，最后一台回来之前订单保持出租中：见 M8 的部分归还 |
| close（结单） | Returned → Closed | 金额最终确定 |
| cancel（取消） | Quote 或 Reserved → Cancelled | 释放占用；可选的原因记在事件里 |

`OrderStateMachine` 是承载这些规则的纯类：给定状态、操作和分店当地的日期（今天、报价最后有效的一天和取货日期），返回新状态或拒绝原因（409 `INVALID_TRANSITION`），并列出当前允许的操作。每个操作都要求 `If-Match`，接受 `Idempotency-Key`，在同一个事务里写一条 `OrderEvents`，并让订单得到新版本，即使只新增了事件。订单响应里带有 `allowedActions`，界面据此显示按钮，而不是把规则再写一遍。

**提前和逾期归还**

- 提前归还会缩短占用，设备过了周转时间后重新空闲。
- 超过归还时间仍在出租中的订单算逾期。如果这台设备在接下来 24 小时内还有别的占用，分店看板会显示冲突，员工在后面的订单出租时换上另一台设备。
- 逾期归还会把占用延长到实际归还时间，即使与后面的占用重叠，因为设备确实没有按时回来。重叠会作为冲突显示在看板上，而不是被隐藏。

**分店看板**

`GET /api/branches/{id}/board?date=`，针对分店当地的某一天，默认是分店的今天。员工看自己所属分店的看板，区域经理看本区域的，管理员看所有看板；其他分店的看板返回 403，因为分店对所有人可见。

- 待取货：取货日期是这一天的已预订订单，按取货时间排序。
- 到期归还：归还日期是这一天、尚未逾期的出租中订单，按归还时间排序。
- 逾期：超过归还时间仍在出租中的订单，以当前时刻为准，与日期无关。
- 即将过期的报价：最后有效日是这一天或之后两天之内的报价。
- 冲突，以当前时刻为准：
  - `Overdue`：逾期订单上还在外的设备，它的另一个有效占用在 24 小时内开始或已经开始。
  - `LateReturn`：逾期归还的设备，仍在周转时间内，与它的另一个有效占用重叠；从 M8 起，订单的其他设备还在外时也算。
  - `OutOfService`：已预订订单上在维修或已报废的设备，出租时必须换掉。
- 调拨（从 M8 起）：从本分店调出、发出日期在这一天或之前的已申请调拨，按计划发出时间排序；以及截至此刻正在运往本分店的调拨，按计划到达时间排序。
- 每张订单带有客户、时间、金额和设备编号；每个冲突写明设备、所属订单，以及逾期设备撞上的占用；每个调拨带有编号、两家分店、按各自分店时区偏移给出的计划时间和设备编号。

**种子数据**：每家还没有订单的在用分店得到十二张订单，日期相对于种子在该分店运行的那一天，并挪到最近的营业日；取货在开门后一小时，归还在关门前一小时。其中有两张报价（一张的最后有效日在两天后），三张已预订订单（一张今天取货，另一张明天取货，用的是逾期订单那台设备，看板会显示为冲突），两张出租中订单（一张已逾期），一张带一台损坏设备的已归还订单（选一台之后没有别的占用的设备送修），两张已结单订单（一张晚还了一天），一张取消的报价和一张取消的预订。计价和设备分配由计价服务和可用性服务完成，事件由分店员工在种子运行前的合理时间写入。已有订单的分店不再添加。

**API**

- `GET /api/orders?branchId&status&customerId&from&to&q&page&pageSize`：最新的取货排在前面。`from` 和 `to` 是分店当地的取货日期；`q` 匹配订单号或客户编号、名称的一部分。只列出用户范围内的订单。
- `POST /api/orders`（创建报价）、`GET /api/orders/{id}`、`PUT /api/orders/{id}`（修改报价或已预订的订单：客户、租期、各行和备注；分店不变）。
- `POST /api/orders/{id}/confirm`、`/check-out`、`/check-in`、`/close` 和 `/cancel`。`confirm` 可带 `holdGroupIds`，即要转换的暂留；`cancel` 可带 `reason`，最多 200 个字符。`check-out` 带 `units`，每项是分配的 `assetId` 和实际出租的 `assetTag`；`check-in` 带 `units`，每项是 `assetId`、`condition`（`Good` 或 `Damaged`）和最多 200 个字符的 `note`，从 M8 起可以是还在外的部分或全部设备；`close` 没有请求体。设备的问题以 `units` 下的字段错误返回。都以订单作答。
- `GET /api/orders/{id}/events`：最早的在前，带上操作人，以及适用时的新金额、设备、换机、损坏设备或原因。
- `GET /api/orders/{id}/availability?productId&from&to`：在订单所在分店返回与 `GET /api/availability` 相同的结果，但把订单自己的设备算作空闲，因为保存编辑时会先放弃这些设备再重新分配。M6 新增：M5 走查发现编辑表单的空闲数没有算上它们。
- 订单响应包含分店、客户、价格表、每一行的租金标准、计算过程和设备、以 money 表示的各项金额、`allowedActions` 和 `version`。时间是带分店时区偏移的时刻。
- 创建报价时租期规则与暂留相同：取货不在过去，两端都在营业时间内。客户、分店和产品必须是启用的，与报价接口一样。在用户范围外的分店创建订单返回 403，因为分店对所有人可见；读取或操作则返回 404。
- 修改订单以及确认时的重新计价，遵循同样的租期规则，只是取货时间不得早于订单当前的取货时间，而不是不得早于现在：取货时间已过的订单仍可修改而不必挪动取货时间。
- `GET /api/branches/{id}/board?date=`。

**界面**

- 订单列表，筛选条件放在 URL 里。
- 新建订单在 `/orders/new`，分四步：分店和客户；按分店时钟选取货和归还时间，并显示营业时间；订单行（产品和数量），实时显示可用性和价格；最后复核，在这里存为报价或直接确认。日期放在订单行之前，因为可用性和价格都取决于租期。进入复核时为每一行暂留设备；返回上一步、存为报价或离开表单时释放暂留，确认时转换暂留。某一行暂留不成功，不影响存为报价。报价建好后确认失败，再试只重做确认；API 拒绝确认时报价保留，表单打开该报价。同一表单在 `/orders/{id}/edit` 编辑报价或已预订的订单，不放暂留：已预订的订单保存时由 API 重新分配设备。编辑时的空闲数取自该订单的可用性，因此包含订单自己的设备。
- 订单页：表头、带价格明细的订单行、已分配的设备、根据事件生成的状态时间线，以及 `allowedActions` 对应的按钮。
- 出租对话框（输入或扫描资产编号）和归还对话框（逐台填写状况），各自在订单页下有自己的地址（`/orders/{id}/check-out` 和 `/check-in`）。
- 每个操作都发送加载时的版本和一个 `Idempotency-Key`。连接失败后重发同一个请求时沿用同一个键；只要 API 给出了任何回答，下一次就换新键，因为 API 会把这个回答按键保存 24 小时。
- 分店看板在 `/board`，针对用户可以工作的某家分店和某一天，二者都放在 URL 里；不带日期时显示分店的今天，所以书签会随日子往前走。页面列出当天的取货和归还，以及截至此刻的逾期订单、冲突和即将过期的报价，每一行都链接到对应订单。页面每分钟重新读取一次，也可以手动刷新。

**测试**

- 状态机：每一对状态和操作，允许或拒绝，放在一个表格测试里。
- 集成测试：完整流程；库存已被占用时确认干净地失败；无法满足的修改不改变订单；创建和每个操作的重复请求都是幂等的；过期的 `If-Match` 返回 412。
- 授权：A 分店的员工访问 B 分店的订单得到 404，列表里也永远不会出现；区域经理只能看到本区域。
- 归还时的重新计价使用快照，即使价格表已经变了。
- 前端：新建订单表单，以及各状态下的操作按钮。

**完成标准**：每个角色都能在界面上走完各自权限内的完整流程；上述测试全部在 CI 里通过。

## M6 加固与演示

**目标**：任何人都能跑起来、看得到，并且信得过。

- 一条命令运行整套系统：`docker compose --profile app up` 会构建一个同时提供前端页面的 API 镜像。
  - `Dockerfile` 用 Node 构建前端，用 .NET SDK 构建 API。运行时镜像提供前端的文件，`/api` 以外的其他路径都返回 `index.html`，这样前端路由能加载应用；`/api` 的响应与没有前端时相同。`assets/` 下按内容命名的文件可以缓存一年；`index.html` 每次都重新验证。
  - Compose 在 `Demo` 环境下运行它，地址是 `http://localhost:8180`，旁边是 SQL Server。启动时先把迁移应用到它自己的数据库 `RentalMimicDemo`，数据库是新的就写入种子数据，然后才开始服务。这里的会话 cookie 不带 `Secure`，因为演示环境是 localhost 上的普通 HTTP。
  - CI 每次推送都构建镜像，与 SQL Server 一起启动，检查前端页面、一个前端路由和一个种子用户的登录。
- Playwright 测试主流程（登录、找设备、报价、确认、出租、归还、结单），以及员工被禁止访问其他分店。
  - `scripts/e2e.sh` 构建镜像，用 `compose.e2e.yaml` 在一个新数据库 `RentalMimicE2E` 上启动，在 Chromium 里运行测试，然后停止应用。CI 运行同一个脚本。
  - 应用的时钟从奥克兰时间 2027 年 3 月 2 日（星期二）上午 9 点开始（`Clock:Start`，只有 `Demo` 环境读取它），浏览器的时钟也从这里开始。出租要求取货日期已到，用真实时钟的话，测试结果就取决于运行的时间。
  - 主流程使用奥克兰在该租期内有空闲的任意一种装载机，出租时用小写输入分配到的编号。内容安全策略拦截了任何东西，测试就失败。
- 更大的种子数据，约 10,000 台设备和 100,000 条占用，用来检查查询计划和索引。
  - `dotnet run -- seed-large` 只在 Development 下运行，在配置的服务器上从零建出 `RentalMimicLarge`，从不打开配置的数据库。它先应用迁移和开发种子数据，再按种子数据的产品和分店比例加 9,400 台设备。每台新设备从 120 天前到 30 天后一条接一条地被占用，中间留有空档：大多是一行的订单，按分店的价目表计价，状态由日期决定，有一些已取消；另有维修占用、已释放的暂留，以及不占用设备的报价。随机值是固定的，但日期随运行当天而定，所以数量会略有不同。
  - 最近一次构建有 10,000 台设备、79,150 个订单和 99,236 条占用，用时 2 分 45 秒，环境是一台 Apple 芯片笔记本上 Docker Desktop 里的 SQL Server 2022，amd64 镜像在模拟下运行。
  - 测量时，API 以 Release 方式连接这个数据库运行：`ConnectionStrings__RentalMimic` 指向 `RentalMimicLarge`，`Database__MigrateOnStartup=false`。`scripts/measure.sh` 登录后对奥克兰的主要读取各计时 20 次（之前先不计时地预热同样多次），打印中位数和最慢的一次。不预热时第一轮更慢：刚启动的 API 中，.NET 还在优化它运行的代码；刚建好的数据库上，SQL Server 在最初的查询中创建统计信息，并重新编译一些计划（M7）。这里的计时来自第二轮，效果相同。`scripts/query-plans.sql` 列出 SQL Server 缓存的语句，带每次运行的读取数，以及每个计划查找（seek）或扫描（scan）的索引。完整的计时见 M6 报告。
  - 可用性读取（搜索、数量、日历、时间线）都查找 `IX_Bookings_AssetId_StartAt_Active`，用时 7 到 17 ms，不需要改动。
  - 不带状态的订单列表读取全部订单，再按取货日期排序：跨分店 15,537 次读取，单个分店 3,107 次，两者都约 40 ms。加了两个索引，一个是 `(BranchId, PickupDate)`，一个是包含分店和状态的 `PickupDate`，列表就能按这个顺序直接读取订单：现在单个分店 8 ms，它的第 50 页 11 ms，跨分店 20 ms。
  - 搜索原先通过联接逐个检查每个订单的客户，统计匹配数要 149 ms。现在先找出匹配的客户，再找编号匹配或属于这些客户的订单：统计只要 24 ms，整个请求从 230 ms 降到 126 ms。剩下的时间主要花在匹配编号上，这是一个 `LIKE '%…%'`，要读每个订单的编号。在这个规模下可以接受；下一步会是全文搜索。
  - 分店看板约 135 ms，保持原样。它最慢的两条语句，一条找出冲突背后的逾期设备（4,964 次读取，46 ms），它也会读取所有曾经逾期归还的订单，所以随历史增长；另一条找出已预订订单中不在服务状态的设备（868 次读取，40 ms）。奥克兰有 676 个出租中的订单，所以按状态建索引比读整张表省不了多少。如果历史继续增长，下一步会是针对仍可能冲突的订单建一个筛选索引。
- 用 OpenTelemetry 采集 API 请求和 SQL 的链路追踪与指标，在本地用独立的 Aspire dashboard 容器查看。
  - `/api` 下除健康检查外的每个请求都有链路追踪，它发出的每条 SQL 命令是一个子 span，带命令文本；作为参数发送的值不在其中。后台任务（释放过期的暂留、删除旧的幂等记录）每运行一次也是一个 span，其 SQL 在它下面。指标有请求耗时、SQL 命令耗时和运行时自身的指标。
  - 只有设置了 `OTEL_EXPORTER_OTLP_ENDPOINT` 时，它们才连同日志一起经 OTLP 发出进程。Compose 为应用设置它，指向旁边的 dashboard（`http://localhost:18888`）；dashboard 还在 `127.0.0.1:4317` 上接收用 `dotnet run` 启动的 API 的数据。dashboard 把数据都放在内存里，也不要求登录，所以只在本机监听。端到端测试关掉导出。
  - 有一个测试用内存导出器接住 span 和指标：请求有自己的服务端 span，其下是它的 SQL 命令；健康检查和 SPA 的文件没有 span。在 CI 中，镜像任务读取 dashboard 的 API，检查它那个已登录的请求连同其 SQL 已经到达。
- 一轮安全检查：Cookie 属性、登录限流、安全响应头、依赖审计。规则见授权一节。CI 列出有漏洞的 NuGet 包（包括间接依赖），并运行 `pnpm audit`；中等及以上的 npm 安全公告会让 CI 失败，低级别的记入里程碑报告。
- SPA 在第一次访问某个路由时才加载该页面的代码。首次加载只有应用外壳、登录页和首页；React、React Router 和 TanStack Query 单独放在一个 chunk 里，只在它们升级时才变。首次加载从 1,465 kB（gzip 后 451 kB）降到 966 kB（gzip 后 314 kB），没有超过 500 kB 的 chunk。
- 带截图和简短演示脚本的 README。

## M7 性能与维护

**目标**：收尾 M6 留下的问题：随历史增长或要读每一行的读取，以及让依赖保持最新。

- 在刚建好的数据库上，第一次测量不比之后的慢。曾尝试在更大的种子数据完成时更新统计信息，没有任何变化：第一轮更慢，是因为 .NET 在优化刚启动的 API，以及 SQL Server 在创建统计信息时重新编译了一些计划。`scripts/measure.sh` 现在先把每个请求不计时地发送同样多次。在新的数据库和新的 API 上，它第一轮的结果与第二轮相差只有几毫秒：日历 15.5 和 14.5 ms（之前是 40.9 ms），看板 137.1 和 132.6 ms。
- 分店看板只读取它要显示的数据。每个列表和每种冲突都先在索引中找到相应的订单或设备，然后才读取它们：该分店超过归还时间仍在租的订单、最近 7 天内归还的订单（没有更长的周转时间）、它的报价，以及它不在服务状态的设备。`Orders` 上的一个新索引（分店、状态和实际归还时间，并包含计划归还时间和报价的最后有效日）服务前三者。之前，逾期设备以及逾期订单和即将过期报价的列表会读取该分店的每一个订单，不在服务状态的设备会读取每一条订单行和设备记录。在更大的种子数据上，看板从 132.6 ms 降到 23.6 ms，逾期设备从 4,982 次读取降到 713 次（订单 29 次，设备 684 次）。
- 匹配值中任意部分的搜索在大规模数据上做了测量。M6 测量订单搜索时搜的是 `null`，没有任何订单匹配：`scripts/measure.sh` 从订单响应中一个并不存在的字段读取客户名称。换成真实的词，搜索约 120 ms；当 SQL Server 选择从最新的订单往回读、直到凑满一页匹配时，最慢到 1.3 s：它逐个查找每个订单，并通过子查询检查其客户，而匹配订单很少的词永远凑不满一页。现在先找出匹配的客户，以 id 列表传入（超过 1,000 个时仍用子查询，以免超过 SQL Server 的 2,100 个参数），取货日期索引也包含每个订单的编号和客户，于是订单在索引中就能检查。现在按客户搜索 31 ms，按订单编号的一部分搜索 57 ms，什么都没找到时 50 ms。把 id 作为一个 JSON 参数传入更慢，最多 624 ms。资产搜索不论搜什么词都读全部 10,000 个资产，约 24 ms，保持不变。项目所用的 SQL Server 镜像没有全文搜索。
- Dependabot 为 npm、NuGet、`global.json` 中的 .NET SDK、GitHub Actions 以及 `compose.yaml` 中的镜像提出版本更新（`.github/dependabot.yml`）：每周一新西兰时间早上，每个生态系统的次要和补丁更新合在一个拉取请求中，主要版本更新逐个提出，并且只针对发布至少 7 天的版本。SDK 以及随 .NET 运行时发布的包的主要版本更新被忽略：它们随目标框架一起手动更改。`@types/node` 的主要版本更新也被忽略（后台和前台都是），它的类型跟随项目运行的 Node 版本（24）。有两样没有纳入。Dockerfile 的基础镜像是浮动标签（`node:24-alpine`、`10.0`），构建镜像时已经会取到每个补丁，它们的主要版本跟随项目的 Node 和 .NET 版本。SQL Server 镜像在 `compose.yaml` 和集成测试中都固定了版本，并且运行着开发数据库，所以手动更新。项目固定了 pnpm 版本时，pnpm 12 会把 `pnpm-lock.yaml` 写成两个 YAML 文档，GitHub 的依赖关系图读不了这种格式：Dependabot 仍会为前端提出更新，但不会为它发出安全警报，CI 中的 `pnpm audit` 仍是这方面的检查。
- 镜像（M15，`.github/workflows/publish-images.yml`）：`main` 上的 CI 通过后，一个 workflow 构建应用镜像和前台镜像，作为 `ghcr.io/<owner>/rental-mimic` 和 `ghcr.io/<owner>/rental-mimic-storefront` 推送到 GitHub 的容器镜像仓库，用提交号打标签。它用 workflow 自己的令牌登录，不需要云账号；拉取请求不发布任何东西。手动运行时只构建，除非要求推送。包的可见性要由项目负责人在第一次推送后到 GitHub 上检查。
- CodeQL（M15，`.github/workflows/codeql.yml`）不构建项目，直接扫描 C# 和 TypeScript，在推送到 `main`、拉取请求以及每周日运行；它的发现显示在仓库的 Security 标签页下。
- ESLint 下的 minimatch 升级到 11.0.10，越过它的低级别安全公告，所以 `pnpm audit` 什么也不报告。修复版本在 12 月 8 日满 7 天后，pnpm 才装入它。

**退出标准**：每项改动都在更大的种子数据上做前后测量，设计文档记录数字；看板和搜索返回的结果与以前相同，并有测试；`pnpm audit` 没有报告；CI 是绿的。

## M8 调拨与部分归还

**目标**：在分店之间调动设备，让订单的设备可以分批归还，并在分配设备时尽量保留长段的空闲时间。

**调拨**

一次调拨把 1 到 20 台设备从一家分店调到另一家，这是设备更换分店的唯一途径。它属于一个新模块 Transfers：通过 Availability 占用设备，通过 Catalogue 移动设备，并读取 Branches 的日历。

| 表 | 列 |
| --- | --- |
| Transfers | Id, Number, FromBranchId, ToBranchId, Status（`Requested`、`InTransit`、`Received`、`Cancelled`）, DispatchAt, ArriveAt, DispatchDate, ArriveDate, DispatchedAt, DispatchedBy, ReceivedAt, ReceivedBy, CancelledAt, CancelledBy, CancelReason, Note, RowVersion, 审计列 |
| TransferAssets | Id, TransferId, AssetId, BookingId |

- `Number` 是 `TRF-` 加上补足五位的 ID，和客户编号一样由数据库计算。`DispatchDate` 是计划发出时间在调出分店的日期，`ArriveDate` 是计划到达时间在调入分店的日期，供列表和看板使用。索引：(FromBranchId, Status, DispatchDate) 和 (ToBranchId, Status, ArriveDate)。
- 检查约束守住数据库能看到的规则：状态名称；两家分店不同；到达晚于发出；实际时间和记录人只出现在记录它们的状态里，且接收晚于发出。

```mermaid
stateDiagram-v2
    [*] --> Requested
    Requested --> InTransit: dispatch
    Requested --> Cancelled: cancel
    InTransit --> Received: receive
```

| 操作 | 状态变化 | 规则 |
| --- | --- | --- |
| request（申请） | → Requested | 两家不同的、启用中的分店。每台设备都在调出分店，且没有报废。发出时间按调出分店的时钟，到达时间按调入分店的时钟，规则同 M3 的第 6 条；发出时间作为开始落在调出分店的营业时间内，到达时间作为结束落在调入分店的营业时间内。发出时间不在过去，最多在 365 天之后；到达晚于发出，最多晚 30 天。从发出时间起占用每台设备；如果某台设备有生效中的占用（含周转时间）在发出之后仍占着它，就返回 409 `CONFLICT`，`detail` 里写明它的编号 |
| dispatch（发出） | Requested → InTransit | 不早于调出分店当地的发出日期。每台设备仍在调出分店，并且不在出租中的订单上。早于计划时间发出的设备，不能有其他还没结束的生效占用，它的占用随之改为从实际发出时间开始。记录实际发出时间 |
| receive（接收） | InTransit → Received | 记录实际接收时间。把设备移到调入分店，并在接收时结束它们的占用。维修中的设备仍在维修中 |
| cancel（取消） | Requested → Cancelled | 释放占用；保留最多 200 个字符的可选原因 |

`TransferStateMachine` 和 `OrderStateMachine` 一样是纯类：给定状态、操作，以及调出分店当地的今天和发出日期，返回新状态或拒绝原因（409 `INVALID_TRANSITION`），并列出当前允许的操作。每个操作都需要 `If-Match`，接受 `Idempotency-Key`，并让调拨得到新版本。调拨的响应包含 `allowedActions`：状态允许、且用户有权执行的操作。

**运输中的设备**

- 调拨从计划发出时间起，用一种新的占用类型 `Transfer` 占用每台设备。设备被接收之前，这个占用没有终点：`EndAt` 是计划到达时间，`BlockedUntil` 是 9999 年 12 月 31 日。所以发出之后，调出分店的暂留、订单或维护都不能再占用这台设备，调入分店在设备到达之前也不能占用它：运输中的设备在两家分店都不能被预订。占用的备注写明调拨和调入分店，例如 `TRF-00012 to HAM01`：申请时先在同一个事务里保存调拨，以得到它的编号。
- 申请调拨时像维护一样锁住它的设备，所以同一台设备的调拨和暂留不会同时成功。在发出之前结束的占用保持不变：设备在发出之前仍可出租。
- 接收时，占用在实际接收时间结束，没有周转时间；设备在同一个事务里通过 Catalogue 的 `IAssetMoves` 移到调入分店。从此它就是调入分店的候选设备。
- 取消会释放占用。
- 可用性查询统计的是占用，所以不需要改动：运输中的设备在调出分店算在用，但永远不空闲。时间线把调拨的条形画到范围的边缘，标出调拨编号和调入分店。
- 发出时读取订单设备表来找出租中的设备，分店看板读取调拨表，这些都是查询允许的读取；两个模块不互相调用。

**授权**

| 操作 | 谁可以 |
| --- | --- |
| 列表和查看 | 在任意一端分店工作的人：员工在自己所属分店，区域经理在本区域，管理员在所有分店。其他人得到 404 |
| 申请和取消 | 两家分店都在本区域时的区域经理，以及任意两家分店的管理员。其他人得到 403 |
| 发出 | 在调出分店工作的人 |
| 接收 | 在调入分店工作的人 |

**API**

- `GET /api/transfers?branchId&direction&status&page&pageSize`：计划发出时间最晚的在前。给了 `branchId` 时，`direction` 为 `out`、`in` 或两者；只列出用户范围内的调拨。
- `POST /api/transfers`，带 `Idempotency-Key`：两家分店，按各自分店时钟、精确到分钟的 `dispatchAt` 和 `arriveAt`，设备 ID，以及最多 200 个字符的可选备注。返回 201 和调拨。
- `GET /api/transfers/{id}`，以及 `POST /api/transfers/{id}/dispatch`、`/receive` 和 `/cancel`（可带 `reason`），都需要 `If-Match` 并接受 `Idempotency-Key`，返回调拨。
- `GET /api/transfers/candidates?branchId&productId&dispatchAt`：该产品在分店里没有报废的设备，每台标明在那个时间能否调出，或者是哪个占用挡住了它，供申请表单使用。
- 调拨的响应包含两家分店、按各自分店时区偏移给出的计划时间和实际时间、记录实际时间的人、设备及其编号和产品、`allowedActions` 和 `version`。

**部分归还**

- 归还可以只提交订单的部分设备，每台一次、至少一台，和以前一样附上状况。最后一台设备回来之前，订单保持出租中；之后变为 Returned，实际归还时间取最后一台的。每台设备的占用在它自己归还时结束。
- 对 `OrderStateMachine` 来说，还有设备在外时，归还让订单保持出租中，最后几台回来时订单变为 Returned；由调用者说明是哪一种。每次归还都写一条事件，列出回来的设备。
- 每台设备按订单的租金标准快照，从实际取货到它自己归还的时间计价。还在外的设备在回来之前按计划归还时间计价，计划归还时间过后按最近一次归还的时间计价，所以在那之前总额是暂定的。同一行里租期相同的设备一起计价：一行按租期分成若干部分，每部分有自己的设备、计费时间、计算过程和一台设备的租金。最低收费按每台设备计算，一行的总额是各部分之和，折扣和税不变。只有一个租期的行只有一个部分，所以整单的计价结果不变。M8 之前保存的计算过程读作一个部分。
- 订单的响应给出每台设备的归还时间，以及每行的 `parts`：每部分的数量、设备编号和 `returnedAt`（还在外的设备为 null），以及计费时间、计算过程、租金和总额。不在订单上或已经归还的设备，以 `units[i].assetId` 下的字段错误返回。超过归还时间仍有设备在外的订单算逾期。看板的冲突按每台设备判断：还在外的是 `Overdue`，逾期回来的是 `LateReturn`。

**最优分配**

- M3 的第 7 条规则改为：在调用者优先的设备之后，分配取围绕这段租期的空闲时段最短的空闲设备。一台设备的空闲时段从它上一个生效占用结束（含周转时间）或从现在开始，取较晚的那个，但不晚于这段租期的开始，到它下一个生效占用开始为止。没有下一个占用的时段没有终点，排在所有有终点的时段之后，其中前段空闲最短的在前。资产编号决定平局。
- `BestFit` 是对空闲设备的纯排序，输入是每台设备前后相邻的占用；分配在自己的事务里、在已有的锁之下为空闲的候选设备读取它们。
- 属性测试（FsCheck）：只给空闲设备排序，每台一次，优先的设备在前；没有优先设备时，取排在第一的设备后，剩下的设备中最长的空闲时段，至少和任何其他选择剩下的一样长，其中没有终点的时段比有终点的长，两个没有终点的时段中开始较早的更长；排序与设备传入的顺序无关。
- 在更大的种子数据上用 `scripts/measure-allocation.sh` 测量：Release 构建，在 AKL01 对空闲设备最多的产品（160 台在用，2,034 个占用），先运行 20 次预热，再计时 20 次，每个构建测两遍。暂留一台设备的中位数在最优分配之前是 26 和 31 毫秒，之后两次都是 31 毫秒；确认一台设备的报价之前是 47 和 43 毫秒，之后是 48 和 49 毫秒。读取空闲设备前后的占用最多多花几毫秒，和两遍测量之间的差别相当。

**界面**

- 菜单里的调拨，所有人可见：列表，筛选条件保存在 URL 里；调拨页面显示设备、按各自分店时钟的时间，以及来自 `allowedActions` 的按钮；区域经理和管理员还有 `/transfers/new` 的表单：两家分店，按各自分店时钟、附营业时间的发出和到达时间，然后按产品从候选设备中选设备。
- 分店看板列出发出日期在这一天或之前、仍为申请状态的调拨，以及正在运往本分店的调拨，每行都链接到它的调拨。
- 归还对话框列出还在外的设备，每台有一个“回来了”的勾选框（一开始全部勾选）和它的状况。订单页面显示每台设备的归还时间，一行有多个部分时显示各部分。

**种子数据**：有两家或更多分店的区域，从按编号排第一的分店到第二家得到四个调拨，每种状态一个：上周已接收、明天到达的运输中、今天发出的已申请，以及已取消。每个调拨用的是从发出时起没有任何占用的设备，由区域经理申请，调出分店的员工发出，调入分店的员工接收；只有一家分店的澳大利亚没有调拨。每家分店得到一个有两台设备的出租中订单，其中一台已经归还。`seed-large` 为有另一家分店的区域里的新设备增加调拨：约二十分之一是在第一次占用之前通过已接收的调拨从那家分店来的，约百分之一在最后一次占用之后有一个已申请的调拨。它们使用自己的随机数，所以大种子数据的其余部分保持不变。

**测试**

- 单元测试：`TransferStateMachine` 用一个表格测试；最优分配的排序用表格和属性测试；同一行的设备在不同时间回来时的计价。
- 集成测试：每个调拨操作、它的规则和授权失败；运输中的设备在两家分店都不空闲，接收后在调入分店空闲；对最后一台空闲设备并发的暂留和一个调拨，恰好一个成功；分两步的归还，包括价格、占用、事件和状态；看板的调拨列表和按设备判断的冲突。
- 前端：调拨表单和页面、只勾选部分设备的归还对话框，以及看板的列表。
- 端到端：区域经理申请调拨，调出分店的员工发出，调入分店的员工接收。

**退出标准**：上面每条规则都有一个点名它的测试；调拨的并发测试在 CI 中连续 10 次通过；在更大的种子数据上测量最优分配前后的暂留和确认，设计文档记录数字；CI 通过。

## M9 价格扩展

**目标**：像租赁公司那样为周末租用和长期租用定价，并让客户拥有自己的租金标准，同时不破坏 M4 计算器保持的不变式。

**数据**

| 表 | 改动 |
| --- | --- |
| PriceRates | WeekendRate（可选）, LongTermRate（可选） |
| PriceLists | CustomerId（可选）：价格表属于一个区域、一个客户，或者都不属于（默认价格表） |
| OrderLines | PriceListId：该行计价所用的价格表 |

- 两个新租金标准和其他租金标准一样精确到分，最多 9,999,999.99。周末价不低于日租：一个周末比一天长，这个价格永远不会和半日或单日竞争。长租价大于 0，且不超过月租。`CK_PriceRates_Amounts` 在数据库里也保证这些规则。
- 价格表不会同时有区域和客户，由一个检查约束保证。(RegionId, ValidFrom) 上的唯一索引覆盖没有客户的价格表。每个客户在同一货币和 `ValidFrom` 上最多一张价格表，由有客户的价格表上 (CustomerId, Currency, ValidFrom) 的唯一索引保证。
- 已有订单的 `OrderLines.PriceListId` 用订单的价格表填充。M9 之前写入的订单 `RatesSnapshot` 没有这两个新租金标准，计价和以前一样。

**周末价**

周五 12:00 起取货、在之后的周一 12:00 前归还的租用，每台设备最多收周末价：

- 窗口在分店的挂钟时间上从周五 12:00 到周一 12:00，和计费时长的算法一样，所以窗口内的夏令时切换不改变任何东西。归还时间先减去宽限期再比较：周一 13:00 归还仍在窗口内。
- 取货可以在窗口内的任何一天，只要两端在同一个窗口里。周四取货，或者在周一的宽限期之后归还的租用，没有周末价。
- 在窗口内，周末价低于计费天数的租金时，每台设备的租金就是周末价。明细则为 `1 × weekend`。一个周末最多 3 个计费天，所以它在明细里算 3 天。
- 最低收费、折扣和税额照旧在它之后计算。

**长租价**

长租价是每 28 天的价格，用于 84 个计费天或更长的租用：

- 84 天或更长时，租金是天、周和长租月的最便宜组合，与月租的算法相同。明细里的单位叫 `long-term month`。
- 更短的租用永远不会比按长租价租 84 天更贵：当那个费用低于该租用本身的费用时，就收那个费用，明细为那 84 天的单位。所以更长的租用永远不会更便宜。
- 半日租用按半日价计费，但永远不超过单个计费天的费用。只有周租、月租或按长租价 84 天的费用低于半日价时才会改变结果：这时半日就收那个费用。这是属性测试发现的（#134）。

月租、周末和长租三种算法费用相同时，普通算法胜出；其次是周末；最后是长租。报价行会说明用了哪种价格：`standard`、`weekend` 或 `longTerm`。

**客户价格表**

- 管理员为一个账户客户开一张价格表，货币为 NZD 或 AUD，从某个 `ValidFrom` 日期起生效；创建后其客户和货币不能再改。它不必为每个产品定价。新版本和其他价格表一样是副本。
- 对报价的每一行，客户在分店所在区域货币下 `ValidFrom` 不晚于取货日期的最新价格表优先，前提是它为该产品定价。否则该行照旧按区域或默认价格表计价。`ValidFrom` 更晚的客户价格表完全取代较早的版本：新版本没有的产品退回区域或默认价格表，而不是旧版本。
- 区域或默认价格表仍然必须适用，如 M4 所述：客户价格表是在它之上的补充。报价的 `priceList` 仍是那张价格表；每一行现在写明自己的价格表。
- 按客户价格表计价的行没有客户折扣：它的租金标准已经是该客户的。按区域或默认价格表计价的行照旧享受折扣。
- 订单在 `OrderLines.PriceListId` 里保存每一行的价格表；重新计价订单（M5 的编辑）会重新选择。
- 所有已登录用户都可以查看客户价格表，和查看其他价格表一样；只有管理员可以开立或修改。为散客或停用客户开价格表会被拒绝，返回字段错误。

**API**

- `ProductRates` 增加 `weekendRate` 和 `longTermRate`，都是可选的金额字符串；`PUT /api/price-lists/{id}/rates` 接受它们。
- 为客户开价格表时，`POST /api/price-lists` 用 `customerId` 代替 `regionId`。`GET /api/price-lists?customerId=` 列出一个客户的价格表；不带它时，客户价格表排在区域价格表之后，按客户名称、再按币种排序，最新版本在前。价格表的摘要和页面带上它的客户。
- 报价和订单的每一行增加 `priceList`（计价所用的价格表）和 `rate`（`standard`、`weekend` 或 `longTerm`）。`ChargeUnit` 增加 `Weekend` 和 `LongTermMonth`。

**界面**

- 价格表编辑器多了两列：周末和长租，校验和字段错误与其他列相同；“+x %”也会调整它们。
- 客户页面列出它的价格表，管理员可以在那里开立新的。价格表页面把客户价格表单独分成一组。
- 报价计算器和订单页面显示每一行的价格表，用了周末价或长租价时显示一个标签。来自客户价格表的行不显示折扣，并说明原因。

**测试**

- 表驱动：周末窗口的边界（周五 11:59 和 12:00，周一 13:00 和 13:01），跨越夏令时开始和结束，半日，最低收费，以及周末价并不更便宜的情况；长租价在 83、84 和 85 天，以及前后的周租和月租；平局时的先后顺序。
- 属性测试（FsCheck），扩展到随机的周末价和长租价，以及一周中每一天的取货：从同一取货时间开始，更长的租用永远不会更便宜；周末价或长租价永远不会让租用比没有它时更贵；没有负数金额；折扣在租金之后、税额之前计算，且永远不用于来自客户价格表的行。
- 集成：每一行价格表的选择（客户、区域、默认），货币，`ValidFrom` 边界，客户的新版本缺少某产品，折扣规则，订单上的快照，客户价格表的授权；通过价格表 API 读写新租金标准及其检查约束。
- 前端：编辑器的新列，客户的价格表，以及报价中每一行的价格和价格表的计算过程。

**种子数据**：在每张价格表里，日租低于 300 的产品有两天日租的周末价，日租 100 及以上的产品有十天日租的长租价；北部的价格表随其他价格一起调整它们。两个账户客户各得到一张从 2026 年 1 月 1 日起的 NZD 价格表，以客户命名。第一个有折扣的有效账户客户 Totara Earthworks Ltd（20%）得到八种挖掘机和前四种装载机，比默认价格表低 10%；第一个没有折扣的 Basalt Civil Ltd 得到八种臂式升降机，低 15%。客户价格表只为有效的账户客户添加，按客户和开始日期匹配。`seed-large` 不使用有自己价格表的客户，因为它用一份报价、按分店的价格表为每个产品的订单定价。

**退出标准**：上面每条规则都有一个点名它的测试；属性测试用新的生成器在 CI 中运行；报价计算器显示的数字与 API 一致；CI 通过。

## M10 用户与实时

**目标**：让管理员管理种子数据现在创建的用户，用第二个因素保护登录，为谁改了访问权限、谁登录过留下只能插入的记录，并让分店看板在变化发生时就显示出来。

**数据**

| 表 | 改动 |
| --- | --- |
| Users | IsActive（默认 true）。Identity 的 `TwoFactorEnabled`、`SecurityStamp`、`AccessFailedCount` 和 `LockoutEnd` 列开始使用 |
| UserTokens | Identity 的这张表开始使用：每个用户的验证器密钥和未用的恢复码，按 Identity 的方式以明文保存 |
| AuditEntries | Id、At、Kind、ActorUserId（可选：登录失败时没有人登录）、SubjectUserId（可选）、Email（登录时输入的原样）、Details（一句简短的英文）、IpAddress |

- `AuditEntries` 只能插入。一个触发器以错误拒绝每个 `UPDATE` 和 `DELETE`，应用的 `DbContext` 也拒绝保存被修改或删除的记录。测试重置在自己删除前后关闭和打开这个触发器。
- 记录和它记录的改动在同一个事务里写入，所以失败的改动不留下记录，记录也不会记下没有发生的改动。
- 类型有 `UserCreated`、`UserChanged`、`UserDisabled`、`UserEnabled`、`PasswordSet`（管理员设置）、`PasswordChanged`（用户自己修改）、`TwoFactorEnabled`、`TwoFactorDisabled`、`TwoFactorReset`（管理员关闭）、`RecoveryCodesRenewed`、`SignedIn`、`SignInFailed` 和 `SignedOut`。`UserChanged` 写明改动的每个字段，从什么改成什么。

**用户管理**

- 管理员列出用户，可以按姓名或邮箱搜索，按角色和是否有效筛选，并打开一个用户。
- 管理员创建用户时填写姓名、邮箱、角色、员工的所属分店或区域经理的区域，以及初始密码。邮箱唯一；管理员既没有分店也没有区域。
- 管理员修改用户的姓名、角色、所属分店和区域，停用或启用用户，并设置新密码。管理员不能停用自己，也不能改自己的角色，所以总会剩下一个有效的管理员。
- 每个用户都可以修改自己的密码，需要提供当前密码。
- 停用的用户不能登录：回答与密码错误时相同的 401。
- 每个请求都用用户的安全戳检查 cookie，并从用户重新读取其声明。停用用户或为其设置密码会更新安全戳，所以其会话在下一个请求时结束。角色、分店或区域改变的用户在下一个请求时得到新的声明，不必重新登录。
- 修改自己的密码或双因素登录也会更新安全戳：自己的其他会话结束，做出改动的那个会话重新登录。
- 这个检查在每个请求上需要几次小的读取；M10 报告会测量它们。

**双因素登录**

- 用户在自己的账户页面用验证器应用开启它（TOTP，RFC 6238，30 秒一步，六位数字）：页面以二维码和文本显示一个新密钥，用户用应用中的验证码确认。开启时得到十个恢复码，只显示一次；用户可以更新它们，旧的随之失效。
- 之后登录分两步。密码这一步回答 200 并带 `twoFactorRequired`，设置一个第二步用的短期 cookie，但不登录。第二步接受应用中的验证码，或者一个只能用一次的恢复码。
- 错误的验证码与错误的密码计入同一个锁定，第二步共用登录的频率限制。
- 用户用一个验证码关闭它。管理员可以为丢失设备的用户关闭它；该用户之后只用密码登录，也可以再次开启。
- 验证码跟随真实时间，和手机上的一样：Identity 读取系统时钟，而不是应用的 `TimeProvider`，所以演示和端到端测试的时钟只移动应用中的日期。

**审计日志**

- 管理员在单独的页面上阅读日志，最新的在前，可以按用户（作为操作者或对象）、类型和日期筛选，并分页。
- 每次登录都记下输入的邮箱和客户端地址；失败的登录不说明邮箱是否存在，正如 API 的回答也不说明。

**实时分店看板**

- 位于 `/api/hubs/board` 的 SignalR hub 在分店的订单、占用或调拨改变时通知正在看该分店看板的用户。客户端只能加入它有权读取的分店看板（`work-at-branch`），hub 在每次加入时都会再检查。
- 改动在保存时收集：工作单元中的订单、占用和调拨，以及它们涉及的分店（调拨的两端），在事务提交后发出。后台任务的改动，例如过期的暂留，也以同样方式发出。消息只带分店 id；看板自己重新读取。
- 看板页面加入其分店的组，每收到一条消息就重新读取看板，最多每秒一次。无论是否实时，它都保持每分钟刷新一次，用于只随时间变化的内容，比如取货变成逾期；它还显示自己是否实时。

**API**

- `GET /api/users?q&role&active&page&pageSize`、`GET /api/users/{id}`、`POST /api/users`、`PUT /api/users/{id}`（姓名、角色、分店、区域，带 `If-Match`）、`POST /api/users/{id}/disable`、`POST /api/users/{id}/enable`、`POST /api/users/{id}/password`、`DELETE /api/users/{id}/two-factor`：只限管理员。
- `PUT /api/auth/password`（当前密码和新密码）。`GET /api/auth/two-factor`、`POST /api/auth/two-factor/key`（新密钥）、`POST /api/auth/two-factor`（用验证码开启）、`DELETE /api/auth/two-factor`（用验证码关闭）、`POST /api/auth/two-factor/recovery-codes`（更新）。
- `POST /api/auth/login` 回答 `twoFactorRequired`；`POST /api/auth/login/two-factor` 接受 `code` 或 `recoveryCode`。
- `GET /api/audit?userId&kind&from&to&page&pageSize`：只限管理员。
- `/api/hubs/board`：`JoinBoard(branchId)` 和 `LeaveBoard(branchId)`；服务器发送 `BoardChanged(branchId)`。

**界面**

- 用户：列表和用户页面，管理员在那里修改用户、停用或启用、设置密码，并关闭双因素登录。
- 账户：已登录用户自己的页面，用来修改密码，开启或关闭双因素登录，显示二维码和恢复码。
- 账户需要时，登录在密码之后要求验证码，也接受恢复码。
- 审计日志：管理员的页面，带筛选。
- 看板显示自己是否实时。

**测试**

- 集成测试：每种用户改动及其授权、关于自己账户的规则、停用用户的登录和其已打开会话的下一个请求、角色改变后的声明；双因素的开启、用验证码和用恢复码登录、同一个恢复码用两次、错误的验证码和锁定、第二步的频率限制，以及管理员的关闭；每种改动的审计记录，在改动的事务中写入，改动失败时没有记录，以及记录不能被修改或删除；hub 把一家分店的改动发给该分店的用户而不发给其他人，拒绝用户范围之外的分店，并在提交之后发出，回滚时不发。
- 前端：用户界面、账户页面、登录的两步、审计日志的筛选，以及看板收到消息后重新读取。
- 端到端：一个用户用双因素登录；另一个用户改动订单时，看板不刷新页面就发生变化。

**种子数据**：奥克兰再加两个用户：一个已离职并被停用的员工，以及一个开启双因素登录的值班主管，其验证器密钥在种子数据中固定，以便端到端测试计算验证码。其他种子用户仍然只用密码登录。审计日志从管理员为每个种子用户写下的一条记录开始，接着是管理员停用已离职员工、值班主管开启双因素登录的记录。

**退出标准**：上面每条规则都有一个点名它的测试；双因素和实时看板的端到端测试在 CI 中通过；CI 通过。

## M11 公开目录

**目标**：一个公开网站，即前台，任何人不用登录就能浏览设备和分店。页面在服务器上渲染，所以搜索引擎和不开 JavaScript 的访客也能拿到完整页面。这一期只读：客户账户在 M12，在线预订在 M13。

前台是一个虚构品牌 Mimic Hire 的网站，文案、logo 和图片也都是虚构的。

**数据**

| 表 | 改动 |
| --- | --- |
| Categories、Products、Branches | Slug，在表内唯一 |
| ProductImages | Id、ProductId、Key（内容的 SHA-256 十六进制，再加扩展名）、ContentType、Width、Height、ByteSize、AltText、SortOrder |
| StorefrontNotices | Id、Tag、CreatedAt、Attempts、NextAttemptAt：还没通知前台的缓存标签 |

**前台**

- `storefront/` 里的一个 Next.js 16 应用（App Router、TypeScript、Tailwind CSS v4），有自己的 `package.json`，和后台一样用 Node 24 和 pnpm 12，同样设七天的 `minimumReleaseAge`。
- 它的服务器代码从 `API_URL`（开发时是 `http://localhost:5180`）调用 API。浏览器只和前台自己的源打交道：前台在它的 proxy（`src/proxy.ts`）里把 `/api/public/*`（从 M12 起还有 `/api/shop/*`）转给 API。proxy 在请求到达时读取 `API_URL`，所以同一个镜像在哪里都能运行；`next.config.ts` 里的 rewrites 会在构建时把地址固定下来。其他 API 路径一律不转。cookie 不按端口隔离，所以后台的端点绝不能经前台访问到。
- 前台的服务器调用 API 时带一个共享令牌（`X-Storefront-Token`；前台里是 `API_TOKEN`，API 里是 `Storefront:ApiToken`）。它替访客转发的请求还会写明访客（`X-Storefront-Visitor`）：`X-Forwarded-For` 里的最后一个地址，这个头缺失时 Next.js 会用连接的地址补上。没有令牌时，API 不理会这个头。
- 开发时它在 `http://localhost:5190` 运行；在 compose 的 `app` profile 里，它的镜像在 `http://localhost:8280` 运行（`STOREFRONT_PORT`）。
- 它的镜像（`storefront/Dockerfile`）是 Node 24 Alpine 上的 Next.js standalone 服务器，以 `node` 用户运行；这个用户拥有应用的文件，这样服务器可以把缓存的 API 读取保存在 `.next/cache` 下。它在运行时配置：`API_URL`、`API_TOKEN`、`REVALIDATE_SECRET`、`SITE_URL`，公开演示站点还有 `NO_INDEX`。compose 给前台和应用相同的一次性 token 和密钥，并让应用的 `Storefront:RevalidateUrl` 指向 compose 网络里的前台。
- 它的客户端由 orval 从同一个 `openapi/rental-mimic.json` 生成到 `storefront/src/api/`，只包含 `Public` 标签（从 M12 起还有 `Shop`），从不手改。

| 路径 | 显示 | API 读取 |
| --- | --- | --- |
| `/` | 顶级分类和分店 | 缓存 |
| `/equipment` | 顶级分类及其子分类 | 缓存 |
| `/equipment/[category]` | 一个分类里上架的产品，分页；顶级分类还列出子分类；`?q=` 搜索 | 缓存；搜索每次都重新读取 |
| `/equipment/[category]/[product]` | 一个产品：图片、描述、规格 | 缓存 |
| `/branches`、`/branches/[branch]` | 分店列表；一个分店的地址、电话、营业时间和未来八周的闭店日 | 缓存 |
| `/privacy`、`/terms` | 简短的虚构页面 | 无 |
| `/sitemap.xml`、`/robots.txt` | 所有值得被找到的页面；爬虫可以读什么 | 缓存 |

- 产品的 URL 用它所在子分类的 slug。在别的分类下请求一个产品，会重定向（308）到它自己的 URL。
- 时间和日期都按分店的，和其他地方一样。

**缓存**

- 页面按请求渲染，页面背后的 API 读取走 Next.js 的数据缓存（`fetch` 带 `cache: 'force-cache'`），并按显示的内容打标签：`categories`、`products` 或 `branches`。搜索每次都重新读取。缓存的读取一小时后也会过期，用来兜住没送到的通知。
- 标签故意分得粗。产品的改动可能把它移到另一个分类，或改变分类的数量，所以本来就要丢掉分类的读取；每个产品或分店一个标签的话，slug 改变时还得同时给出旧的和新的；而丢掉一个标签在下次有人访问页面之前不花任何代价。
- 构建前台时 API 并不存在，所以任何读取 API 的内容都不在构建时预渲染；而且每个页面都在被请求时读取站点自己的地址（见下文），所以最终没有任何页面是预渲染的；页面的任何部分也不靠脚本以流式插入，所以不开 JavaScript 的访客能拿到完整页面。不存在的页面回答 404，带 `noindex` 和标题“Page not found”，但正文由浏览器绘制：页面调用 `notFound()` 时，Next.js 发送一个空外壳和页面数据，由浏览器渲染，所以不开 JavaScript 时页面除了标题是空白的。要避免这一点，就得在 proxy 里于每个页面之前先问 API 这个地址是否存在。Cache Components（`'use cache'`）会在构建时预渲染页面，并以流式发送无法预渲染的部分，所以前台不开启它。
- 后台改了分类、产品或其图片、区域、分店或其营业时间和闭店日时，API 告诉前台要丢掉哪些标签：调用前台的 `POST /hooks/revalidate`，请求体为 `{"tags": [...]}`，以共享密钥作 bearer token（API 里是 `Storefront:RevalidateSecret`，前台里是 `REVALIDATE_SECRET`，至少 32 个字符）。前台以恒定时间比较密钥，密钥错误或缺失时回答 401 `UNAUTHENTICATED`，有它不用的标签时回答 400 `VALIDATION_FAILED`，否则立即让每个标签过期。API 启动时检查 `Storefront:RevalidateUrl` 和密钥长度，不合格就不启动。
- 通知经过一个 outbox。Shop 模块里的一个保存拦截器在改动的同一事务里加入 `StorefrontNotices` 行，所以失败的改动什么也不发。一个后台服务每两秒发送到期的行，前台回答 2xx 就删除，其余的稍后重试：5 秒后，然后加倍，最多到 5 分钟，最多 20 次。
- 没有前台时（`Storefront:RevalidateUrl` 为空，测试和默认的开发环境都是这样）什么也不记录。绕过变更跟踪器保存的改动（`ExecuteUpdate`）不会记录；目录和分店的写入都不这样做。
- 可用性、价格和任何与已登录客户有关的内容从不缓存（M13）。

**公开 API**

- `/api/public` 下的端点不用登录就回答，只有 GET，标签为 `Public`。一个客户端地址每分钟最多 120 次请求（`RateLimiting:Public`）；超过就得到 429 `TOO_MANY_REQUESTS` 和 `Retry-After`，和登录一样。带前台令牌的请求算在它写明的访客头上；没有写明访客的是前台自己的读取，不计数，因为前台从一个地址服务所有访客，并且会缓存读到的内容。前台前面没有代理时，访客可以自己发送 `X-Forwarded-For` 并写上任意地址，所以那时限流只能让访客慢下来，挡不住；部署时会在前面放一个设置这个头的代理（M14）。
- 响应是专用类型，只带访客可以看的内容：没有资产标签、序列号、库存数量、周转时间、审计字段或行版本。
- 只出现上架的产品和启用的分店。一个分类在它（直接或经子分类）有上架产品时才出现。
- `GET /api/public/categories`：分类树，顶级分类及其子分类，按后台的顺序，带 slug 和上架产品数。
- `GET /api/public/products?category&q&page&pageSize`：上架产品，按名称排序，和后台一样分页；`category` 是 slug，顶级分类包括它的子分类。
- `GET /api/public/products/{slug}`：一个上架产品，带它的分类和顶级分类、规格和图片；否则 404。
- `GET /api/public/branches` 和 `GET /api/public/branches/{slug}`：启用的分店；单个分店还带每周营业时间，以及从今天到八周后的闭店日，今天按分店的日期。
- `GET /api/public/images/{key}`：图片的字节，带 `Cache-Control: public, max-age=31536000, immutable`，因为 key 就是内容的哈希；没有图片使用的 key 返回 404。它不计入限流：一个页面会显示好几张图片，而浏览器和缓存拿到一张后就会留着。

**Slug**

- 小写字母和数字，中间用单个连字符分隔，最多 60 个字符。顶级分类和子分类共用一套，因为两者都出现在 `/equipment/[category]`。
- 创建请求可以不给 slug：API 从名称生成一个，被占用时依次加 `-2`、`-3` 等。给出的 slug 被占用或不合规则，是字段错误。管理员在后台修改 slug。
- 迁移用同样的规则在 SQL 里从名称为现有的行生成 slug，会冲突的再加上 id。

**产品图片**

- 每个产品最多八张，有顺序；第一张是产品的主图。
- 字节放在 `IImageStore` 后面的图片存储里：一个文件夹（`Storage:ImagesPath`；compose 里是一个 volume），以后可以换成对象存储。测试用内存里的存储。最后一个使用某文件的行删除时，文件也一起删除。
- 管理员用 `POST /api/products/{id}/images?alt=…` 上传，请求体就是图片本身，`Content-Type` 为 `image/png`、`image/jpeg` 或 `image/webp`，最大 2 MB，每边最多 8000 像素，替代文字 1 到 200 个字符。API 核对字节的文件签名和类型是否一致，并用一个小的纯读取器 `ImageHeader` 从文件头读出宽高；不用任何图像库。其他类型的请求体在端点运行前就以 415 拒绝；其他问题都是字段错误。跨站表单不经预检就发不出这些类型，所以"只收 JSON"的规则（M6）只在这一个端点上放行它们。
- `PUT /api/products/{id}/images/{imageId}` 修改替代文字，`PUT /api/products/{id}/images/order` 设置顺序，`DELETE /api/products/{id}/images/{imageId}` 删除一张。仅限管理员。
- 种子数据用代码为每个产品画一张简单的图（用分类颜色的平面图形，写成 PNG），所以演示有图片，而且不涉及任何照片。

**搜索引擎与无障碍**

- 前台自己的地址是 `SITE_URL`（未设置时为 `http://localhost:5190`），在页面被请求时读取，这样同一个镜像可以在任何地方运行。canonical URL、Open Graph、JSON-LD、sitemap 和 robots.txt 都基于它构建；从不基于请求的 `Host`，因为访客可以随意设置它。
- 每个页面都有来自其元数据的标题、描述和 canonical URL，以及 Open Graph 标签；产品页的 Open Graph 图片是它的主图。分类的每一页的 canonical 都指向自己（`?page=2`）；搜索结果是 `noindex, follow`，canonical 指向分类本身。
- 产品页有 `Product` JSON-LD：名称、描述、地址、图片、分类，以及作为 `additionalProperty` 的规格，不带价格或报价：价格取决于分店和时段（M13）。其中每个 `<` 都被转义，所以数据里的任何文字都无法提前结束脚本。
- sitemap 列出首页、设备页及其分类、上架产品（每次读一百个，最多 45,000 个）、分店和两个简短页面，不带日期：公开 API 不告诉什么时候改过。robots.txt 允许页面和 `/api/public/images/`，禁止 `/api/` 的其余部分和 `/hooks/`，并给出 sitemap 地址。
- 页面以 WCAG 2.2 AA 为目标：landmark、跳转链接、只有一个 `h1`、替代文字、足够的对比度，以及用最深的绿色画的可见焦点框，它与所在的白色和浅绿色背景之间有 3:1 的对比度。端到端测试用 axe 检查每个页面。

**安全头**

- 前台在每个响应上发送和 API 相同的安全头（M6），由 `next.config.ts` 设置，并且不发送 `X-Powered-By`。它的内容安全策略和 API 的只有一处不同：脚本可以内联，因为 Next.js 把每个页面的数据写进内联脚本。nonce 可以避免这一点，但它会让每个响应都不同，前台前面就永远无法整页缓存任何页面，而且每个页面都要经过 proxy。前台上没有任何地方从数据渲染 HTML，React 也会转义文本，所以剩下的风险很小。如果前台以后要显示来自数据的 HTML，再重新考虑。开发时策略还允许 `eval`，React 的 fast refresh 需要它。

**API**

- 上面的 `/api/public/*`。
- 分类、产品和分店的请求和响应增加 `slug`（创建时可选）。
- `POST /api/products/{id}/images`、`PUT /api/products/{id}/images/{imageId}`、`PUT /api/products/{id}/images/order`、`DELETE /api/products/{id}/images/{imageId}`；产品响应列出它的图片。

**界面**

- 后台：分类、产品和分店表单上的 slug 字段；产品页上的"图片"标签页，管理员在这里上传、描述、排序和删除图片，其他人只能查看。
- 前台：上面的页面，带品牌和"设备""分店"链接的页头，以及带隐私和条款页面的页脚。

**测试**

- 集成测试：每个公开端点都不用登录，其他端点都不开放；只有上架的产品和启用的分店；每个公开响应和它允许的字段列表对比；公开限流；从名称生成、被占用、不合规则和修改的 slug；按类型、签名、大小和数量上传图片，上传的授权，以及最后一行删除时文件也删除；通知在改动的事务里加入，失败的改动不加；发送器对一个假的前台的重试。
- 单元测试：slug 规则；`ImageHeader` 对 PNG、JPEG 和 WebP 样本以及错误输入的处理；从分店的今天起算的闭店日。
- 前台：用 Vitest、React Testing Library 和 MSW 测试组件；revalidate 钩子的密钥；在别的分类下请求产品时的重定向。
- 端到端（`frontend/e2e/storefront.e2e.ts`，针对两个镜像）：不带 JavaScript 取到的产品页里有产品的名称、描述、规格、canonical URL 和不带价格的 JSON-LD；分类和它的搜索不用 JavaScript 也能用；不存在的页面回答 404，带标题和 `noindex`，浏览器绘制后会说明页面不存在；在后台改了产品名称，15 秒内前台就显示新名称，改回去后又显示旧名称；axe 在任何页面上（包括不存在的页面）都没发现严重或致命的 WCAG 2.2 AA 问题；内容安全策略没有拦下任何东西。

**CI 与 compose**：`storefront` job 运行 lint、格式、类型检查、测试、构建和生成客户端检查；image job 构建并启动两个镜像；端到端 job 也运行前台的测试；Dependabot 覆盖 `storefront/`。compose 的 `app` profile 增加 `storefront` 服务。

**种子数据**：每个分类、产品和分店都有 slug，每个产品有一张图片。

**退出标准**：上面每条规则都有一个点名它的测试；不带 JavaScript 取到的产品页里有它的内容和元数据；后台的改动不用重启就能到达前台；两个镜像用一条命令启动；后台的测试仍然通过；CI 通过。

## M12 客户账户

**目标**：让前台的访客开设账户、确认邮箱、登录、找回忘记的密码并维护自己的资料。这是员工之外的第二种身份，碰不到后台的任何东西。员工在后台能看到哪些客户有在线账户，并可以锁定它。在线预订在 M13：这一期的账户只能登录。

**数据**

| 表 | 变更 |
| --- | --- |
| Users | Kind（`Staff` 或 `Customer`，默认 `Staff`）、CustomerId（可空，有值时唯一，外键指向一个 `Account` 客户）、ClosedAt（可空：客户自己关闭登录的时间）。客户登录开始使用 Identity 的 `EmailConfirmed` 和 `PhoneNumber` |
| EmailOutbox | Id、To、Subject、TextBody、HtmlBody、Purpose、CreatedAt、Attempts、NextAttemptAt、SentAt、LastError：还没发出的邮件，以及已发出的邮件何时发出 |
| DataProtectionKeys | ASP.NET Core 的数据保护密钥，用来签名 cookie 和邮件里的链接 |

- 客户登录是 Identity 用户表里 `Kind = Customer` 的一行，没有角色、没有所属分店、也没有区域。共用这张表就能复用 Identity 的密码哈希、锁定、安全戳，以及它的邮箱确认和重置密码令牌；审计字段也能像记录员工一样记录客户。代价是每个员工界面和查询都必须排除客户登录；M12 在用户列表、审计日志的用户筛选和登录中做到这一点。
- 邮箱地址在整张表里保持唯一，员工和客户一起算：同一个人不能用同一个地址既当员工又当客户。员工用工作邮箱，所以这里不碍事。
- 数据保护密钥从机器的磁盘移到数据库，所以重启容器或多开一个实例，既不会结束会话，也不会让已经发出的邮件里的链接失效。
- 客户登录在邮箱确认之前没有对应的客户。确认时，如果有一个员工建的、同一邮箱、还没有登录的有效 `Account` 客户，就绑定到它（有几个时绑定最早建的那个），保留它的折扣；否则用注册时给的姓名和电话新建一个没有折扣的 `Account` 客户。只有在证明了邮箱属于自己之后才绑定，所以没有人能靠输入别人的邮箱接管一个客户。

**两种身份，互相隔开**

- 员工保留自己的 cookie `rm_auth`（`SameSite=Strict`，10 小时滑动过期）。客户从第二个 cookie 方案 `Shop` 得到自己的 cookie `rm_shop`：`HttpOnly`，`SameSite=Lax`，这样从搜索引擎或邮件链接过来的访客仍然是登录状态，14 天滑动过期，关闭浏览器后仍然保留。它的路径是 `/api/shop`，浏览器不会把它发到别处。跨站表单仍然用不了它：API 只接受 JSON。
- 隔离分三层，每一层都有测试：
  1. 每个方案只读自己的 cookie。员工端点只用员工方案认证，`/api/shop/*` 端点只用 `Shop` 方案认证。
  2. 每个员工端点都要求三种员工角色之一；客户登录一个角色都没有。员工登录对客户登录的回答和密码错误一样。
  3. `shop-customer` 策略要求 `Shop` 方案和声明 `rm:kind` = `customer`。客户登录对员工登录的回答和密码错误一样。
- 有一个测试从应用自己的路由表生成清单：`/api/public`、`/api/shop/auth` 和健康检查之外的每个端点，对客户的 cookie 都回答 401；每个需要登录的 `/api/shop/*` 端点，对员工的 cookie 都回答 401。新的端点不用任何人手动添加就会进入清单。
- 每个请求都对照登录的安全戳检查 `Shop` cookie，和员工 cookie 一样（M10）：关闭账户、重置密码或锁定，都会让这个登录的会话在下一个请求时结束。
- M12 不给客户提供两步登录。
- 前台的 proxy 像转发 `/api/public/*` 一样把 `/api/shop/*` 转给 API，但只带 `rm_shop` cookie：浏览器会把员工 cookie 发给同一主机的每个端口，这里把它丢掉。API 的 `Set-Cookie` 经 proxy 原样返回。

**登录、注册和邮件**

- `POST /api/shop/auth/register` 接收姓名、邮箱、电话（可选）和密码，密码规则和员工一样。无论地址是否已被使用，它都回答 202 和“请查收邮件”，并且从不直接登录，所以回答不会透露某人是否有账户：
  - 新地址得到一个登录和一封确认邮件；
  - 已有未确认客户登录的地址会再收到一次确认邮件；
  - 已有已确认客户登录的地址，或员工用户的地址，会收到一封说明账户已存在的邮件，附带重置密码的链接（员工的地址收到的邮件说明这个地址不能用于前台）。

  密码规则最先检查，对所有地址都一样；每种情况都会计算一次密码哈希，所以字段错误和耗时都区分不出这几种情况。对未确认登录的再次注册保留该登录最初的名字和密码。
- 链接里的令牌和 Identity 自带的一样：生成时间、登录的 id、用途和登录的安全戳，用数据保护密钥签名。它们按应用的时钟生成，所以有效期可以测试；用 base64url 编码，所以能原样放进链接。确认和重置各有自己的密钥，安全戳的任何变化都会让已发出的所有链接失效。
- `POST /api/shop/auth/confirm` 接收登录的 id 和邮件链接里的令牌，确认地址，绑定或新建客户，更新安全戳让链接只能用一次，然后登录。过期、用过或错误的令牌回答 400 `TOKEN_INVALID`。确认链接有效 3 天。`POST /api/shop/auth/confirm/resend` 接收一个邮箱，无论如何都回答 202。
- `POST /api/shop/auth/login` 接收邮箱和密码。错误的密码计入 Identity 的锁定（连续 5 次，锁 5 分钟），和员工一样。密码错误、未知邮箱、员工登录、被锁定或已关闭的账户都得到同样的 401。邮箱未确认的登录可以登录，回答里会说明；M13 不让它预订。
- `POST /api/shop/auth/forgot` 接收一个邮箱，无论如何都回答 202；客户登录会收到一个有效 1 小时的重置链接。`POST /api/shop/auth/reset` 接收登录的 id、令牌和新密码；它更新安全戳，所以链接只能用一次、所有会话都会结束，而且它不直接登录。只有有效的客户登录会收到链接，不论是否已确认。重置也会结束因密码错误造成的锁定。链接有效而新密码不符合规则时，是一个字段错误，链接仍然可用。
- `POST /api/shop/auth/logout` 结束会话。
- 登录的限流（每个客户端每分钟 10 次，M6）覆盖登录、注册、确认、重发、忘记密码和重置密码，经前台按访客计数（M11）。
- 客户的登录（包括失败的）、退出、注册、确认、重置、关闭、锁定和解锁都写进审计日志（M10），新增的种类是 `CustomerRegistered`、`CustomerEmailConfirmed`、`CustomerPasswordReset`、`CustomerClosed`、`CustomerLocked` 和 `CustomerUnlocked`；登录沿用已有的种类。

**邮件 outbox**

- 一封邮件是 `EmailOutbox` 里的一行，和发出它的修改写在同一个事务里，所以失败的修改什么也不发。一个后台服务每 5 秒通过 SMTP（MailKit）发送到期的行，每次发送是一个 trace span；失败的在 1 分钟后重试，然后加倍，最多到 1 小时，最多 10 次。发出的行保留发送时间，去掉包含链接的正文；放弃的行也去掉正文，保留最后一次错误供日志查看。发出或放弃的行 30 天后删除。每次发送的 trace span 带邮件的用途和第几次尝试，日志带用途和 id；两者都不写收件人。
- 每封邮件都有纯文本和 HTML 两种正文，用代码里的简短模板生成，所有值都经过编码。链接指向前台的地址 `Email:SiteUrl`。
- 设置：`Email:SmtpHost`、`Email:SmtpPort`、`Email:From`、`Email:SiteUrl`，对真正的邮件服务器（M15）还有 `Email:SmtpUser` 和 `Email:SmtpPassword`（设置了它们，传输就会登录）以及 `Email:SmtpSecurity`：`Auto`（默认：服务器提供 TLS 就用）、`StartTls`（必须用 TLS，否则不发）、`Tls`（从第一个字节起就是 TLS）或 `None`。没有主机时（测试中和默认的开发环境都是这样）什么也不发，行留着等待；测试读取这些行。`From` 必须是一个名字加一个地址，`SiteUrl` 必须是不带查询串的绝对 http 或 https URL，端口在 1 到 65535 之间，安全模式是这四个之一，用户和密码要么都设置要么都为空；每次启动都会检查，不管有没有主机，有一项不对 API 就不启动。密码是机密：它属于托管平台的机密存储，从不进仓库，保存在邮件上的错误信息也从不包含它。
- 开发、演示和端到端测试把邮件发到 compose 里的本地邮件捕获器 Mailpit：网页在 `http://localhost:8025`，SMTP 在 1025。用 `dotnet run` 运行的 API 设置 `Email:SmtpHost=localhost` 和 `Email:SmtpPort=1025` 就发到它那里。

**我的账户**

- `GET /api/shop/me`：邮箱、是否已确认、姓名、电话，以及有了客户之后的客户 id。有了客户之后，姓名和电话是客户的，在那之前是注册时填的。有了客户之后，客户的版本就是 ETag。
- `PUT /api/shop/me` 修改姓名和电话，对客户带 `If-Match`，因为员工也可能在改它；需要已确认的邮箱，没有确认的登录得到 403。
- `PUT /api/shop/me/password` 接收当前密码和新密码；这个登录的其他会话结束，当前会话重新登录。当前密码不对是 `currentPassword` 上的字段错误。
- `POST /api/shop/me/close` 接收密码并关闭账户：登录被停用并标记为已关闭（`ClosedAt`），会话结束；客户和它的订单保留。员工锁定的登录被停用但没有 `ClosedAt`。关闭的账户不能从前台重新打开；分店可以解锁它。在那之前，忘记密码和重发确认邮件都不会给它发信，用它的地址注册会收到一封邮件，说明分店可以重新打开它。
- 修改密码和关闭账户计入登录限流，因为在那里输错密码和别处一样是一次猜测。

**后台**

- 客户页面显示它的在线登录（如果有）：邮箱，以及它是正常、已锁定还是已关闭。登录在邮箱确认时才关联到客户，所以等待确认的登录不会出现在任何客户上。
- 管理员和区域经理（任何区域的，因为客户属于整个公司）可以锁定和解锁客户的登录（`POST /api/customers/{id}/login/lock`、`/unlock`）。锁定会停用登录但不设置 `ClosedAt`，并更新它的安全戳，所以它的会话结束，已经发出的邮件链接也失效。解锁会启用被锁定或已关闭的登录，清除 `ClosedAt` 和密码错误导致的锁定，并更新安全戳。两者都返回客户；没有需要改变的就不做改变，有改变时写入 `CustomerLocked` 或 `CustomerUnlocked`。没有登录的客户返回 404。
- 用户列表、用户页面和审计日志的用户筛选只显示员工。

**前台**

- `/account` 下的页面：登录、注册、确认（来自邮件链接）、忘记密码、重置密码（来自邮件链接），以及包含资料、密码和关闭账户的账户页面。它们是 `noindex`，按每个访客渲染，并且需要 JavaScript：它们的表单是客户端组件，经 proxy 调用 `/api/shop/*`，并像后台一样把字段错误显示在对应字段下面。
- 页头显示“Sign in”或客户的名字，由一个小的客户端组件读取，所以缓存的目录页面对每个访客都一样。
- 未登录的访客打开需要登录的页面时，会被带到登录页，登录后再回来。

**API**

- 如上所述的 `/api/shop/auth/*`，匿名可用；`/api/shop/me*` 在 `shop-customer` 策略之后。两者都标为 `Shop`；前台的客户端从 `Public` 和 `Shop` 两个标签生成。
- `GET /api/customers/{id}` 增加 `onlineLogin`：null，或登录的邮箱和状态 `Active`、`Locked` 或 `Closed`。`POST /api/customers/{id}/login/lock` 和 `/unlock` 返回客户，使用 `manage-customer-logins` 策略。

**测试**

- 集成测试：两个方向的路由表矩阵；客户登录、它的锁定和限流、每种失败得到同样的 401；注册的三种情况和它们的邮件，全部回答 202；确认时绑定员工建的客户并保留折扣、新建客户、拒绝过期、用过或错误的令牌；重置会结束会话并拒绝用过的链接；账户端点和 `If-Match`；关闭、锁定和解锁以及它们结束的会话；outbox 行写在修改的事务里，修改失败时没有行；发送器对一个假 SMTP 服务器的重试；用户列表里没有客户。
- 单元测试：邮件模板会对给它的内容编码；outbox 的重试时间表。
- 前台：账户表单、它们的字段错误，以及页头的两种状态。
- 端到端：注册，从 Mailpit 的 API 读取链接，确认，退出再登录，重置密码并用新密码登录；客户碰不到后台的 API，员工也碰不到客户账户的 API。

**种子数据**：给那个有账户、有折扣的虚构客户建一个已确认的客户登录，让演示可以登录前台；其他客户没有。

**CI 与 compose**：Mailpit 加入 compose 的 `app` profile 和端到端运行；应用的邮件设置指向它。

**退出标准**：隔离矩阵覆盖每个端点并通过；没有任何回答透露一个邮箱是否有账户；端到端测试里的每封邮件都到达 Mailpit；CI 是绿的。

## M13 在线预订

**目标**：让邮箱已确认的客户在前台选一个分店和一个时段，把设备放进购物车，并下一个立即预留的订单；查看自己的订单，并在时间还早时在线取消。员工用他们已经在用的界面处理在线订单。客户在分店付款：M13 里线上不收钱。

**数据**

| 表 | 变化 |
| --- | --- |
| Carts | Id、UserId（客户登录，唯一）、BranchId、PickupAt、ReturnAt（分店本地时间，和订单一样）、RowVersion、审计列 |
| CartLines | Id、CartId、ProductId（在购物车内唯一）、Quantity、HoldGroupId（这一行当前或最后一次的 hold） |
| Orders | Source（`BackOffice` 或 `Online`，默认 `BackOffice`）：订单是在哪里下的。现有订单为 `BackOffice` |

- 购物车就是一组 hold（M3）。它有一个分店和一个时段，和订单一样；每一行用自己的 hold 组占住它的设备，由客户的登录创建。hold 持续 15 分钟，和员工的 hold 一样。
- 一个购物车所有行加起来最多 20 件，一个登录只有一个购物车。下单后购物车被删除；一天没有任何行的购物车由每小时运行的任务删除。
- 在线订单和其他订单是同一种记录，只是 `Source = Online`。它的事件记录客户的登录为操作者；后台把它显示为“在线客户”。取货、归还和关闭都是员工平常的操作。

**下单流程**

```mermaid
sequenceDiagram
    actor C as 客户
    participant S as 前台
    participant A as API
    participant E as Mailpit
    actor T as 员工
    C->>S: 产品页：分店、时段、数量
    S->>A: GET /api/public/availability
    A-->>S: 可用性档位和标价
    C->>S: 加入购物车
    S->>A: POST /api/shop/cart/lines
    A-->>S: 购物车，这一行被占住 15 分钟
    C->>S: 下单
    S->>A: POST /api/shop/orders（If-Match、Idempotency-Key、expectedTotal）
    Note over A: 一个事务：重新定价、建单、<br/>转换 hold、分配设备、预留、写入邮件、删除购物车
    A-->>S: 201 和订单，或 409 NOT_AVAILABLE 或 PRICE_CHANGED
    A--)E: 订单确认邮件
    T->>A: 订单列表筛选在线订单；照常取货
```

**面向公众的可用性和价格**

- `GET /api/public/availability?branch&product&quantity&from&to` 接受分店和产品的 slug、1 到 20 件，以及分店本地时间的时段。它返回一个档位而不是数量：`Available`、`Few` 或 `None`，由一个纯规则（`AvailabilityBand`）决定：空闲的少于所要的件数时为 `None`，空闲的多出不到两件时为 `Few`，否则为 `Available`。数量不对外。
- 同一个回答带上这些设备在这个时段的标价：分店的价目表（M4、M9），不含任何客户的折扣或专属价目表，带计费天数、税和总额，用分店的货币。价目表里没有这个产品的价格时，价格为 null，档位照样显示。
- 时段遵守订单的规则：不早于现在开始，最多提前 365 天，两端都在分店的营业时间内（M3）。违反规则的时段是字段错误。未知或停用的分店或产品、超出范围的数量也是字段错误，各自以查询参数的名字为键：回答从不是 404。
- 这个端点是匿名的，受公开限流（M11）约束，并回答 `Cache-Control: no-store`。前台从浏览器读取它，所以缓存的产品页对每个访客都一样。

**购物车**

都在 `/api/shop/cart` 下，只给已登录、邮箱已确认、客户有效的客户登录。未登录得到 401；邮箱未确认或客户已停用的登录得到 403。每个回答都是整个购物车，版本作为 `ETag`，并带 `Cache-Control: no-store`。

- `GET` 返回分店、时段，以及每一行的产品、数量、hold 是否有效、有效到何时，和客户的价格：计费时长、客户的折扣和专属价目表（M9），以及合计。没有购物车的登录得到一个空的，不带版本。
- `PUT` 设置分店和时段，要求 `If-Match`。每一行在一个事务里为新的分店和时段重新占用：释放旧的 hold，放上新的。只要有一行占不到，就什么都不变，回答 409 `NOT_AVAILABLE` 并指出是哪个产品。没有购物车的登录得到 404。
- `POST /lines` 加入一个产品和数量，或者加到它已有的行上；分店和时段随第一行一起给出，之后的行如果给出别的分店或时段，就是字段错误（`branch`）：移动购物车用 `PUT`。这一行立即被占住；空闲不够时回答 409 `NOT_AVAILABLE`，购物车保持原样。
- `PUT /lines/{product}` 改一行的数量并重新占用；`DELETE /lines/{product}` 删除这一行并释放它的 hold。
- `POST /hold` 重新占用每个 hold 已过期的行。占不到的行会被报告出来并保留数量，客户可以改时段或删除它。
- 购物车的改动有自己的限流，每个登录每分钟 30 次（`RateLimiting:Cart`），因为每次改动都会锁定设备。它是一个端点过滤器：应用的限流器在知道是哪个登录之前就运行了。
- 同一个登录同时发出的改动可能争抢它的购物车那一行或同一行商品。碰到唯一索引或版本已变的改动会被回滚，并在购物车的当前状态上重新执行，最多 10 次，之后回答 409 `CONFLICT`。过期的 `If-Match` 仍然是 412。

**下单**

`POST /api/shop/orders`，带 `If-Match`（购物车的版本）、`Idempotency-Key`（可选，和员工端点一样）和 `expectedTotal`：客户看到的总额。在一个事务里：

1. 读取购物车并核对版本。
2. 按客户的价格定价，和员工此刻定价一样。如果总额和 `expectedTotal` 不同，回答 409 `PRICE_CHANGED` 并给出新的总额，什么都不变。
3. 以 `Source = Online` 建单并立即确认：客户从不会看到报价。
4. 转换购物车里有效的 hold，就像员工确认时转换自己放的 hold 一样（M5），并为每一行分配设备。只要有一行分不到，回答 409 `NOT_AVAILABLE` 并指出产品，什么都不变。
5. 订单为 `Reserved`，带事件 `Created` 和 `Confirmed`。
6. 写入一封确认邮件（M12），包括订单号、分店和地址、时间、各行和到分店支付的总额，以及订单页面的链接。
7. 删除购物车。

回答是 201 和订单。用同一个 key 重复请求得到同样的回答，所以丢失的回答不会造成第二个订单；不带 key 的第二次请求找不到购物车，回答 409 `CONFLICT`。订单的回答只包含客户可以看的内容：没有设备标签、价目表或员工备注。`PRICE_CHANGED` 是新的错误码。

建单和确认的核心从员工端点移到 Orders 模块的 `IOrderBooking`，员工端点和前台都调用它。员工端点保留它们对分店范围的检查和它们的回答；它们的测试不变。

**我的订单**

- `GET /api/shop/orders`：客户的订单，按取货时间从新到旧，不论是在线下的还是在柜台下的，不含报价，因为报价是员工的草稿。`GET /api/shop/orders/{number}`：其中一个订单，带状态、分店、时间、各行和合计。别的客户的订单或报价是 404。
- `POST /api/shop/orders/{number}/cancel`，带 `If-Match` 和可选的 `Idempotency-Key`，可以在取货前 24 小时之前取消一个已预留的在线订单，这是这家虚构公司的规则（`OnlineCancelRule`，一个由状态、来源、取货时刻和现在决定的纯函数）。这 24 小时是经过的时间，所以跨过夏令时变化时，截止时间在分店的钟上会移动一小时。更晚，或者是员工下的订单，回答 409 `INVALID_TRANSITION` 并提示联系分店。每个订单的回答都带 `canCancel`、`cancelUntil` 和 `cancelReason`。取消会释放预订、写入由客户登录操作的 `Cancelled` 事件并写入一封邮件。员工取消和在线取消共用 `IOrderBooking.CancelAsync`。

**前台**

- 产品页上的预订面板，一个客户端组件：分店、取货和归还时间（带每个分店的营业时间）以及数量；它显示这些条件下的档位和标价。“加入购物车”会把未登录的访客带到登录页再带回来。购物车已经有分店和时段时，面板使用它们；修改它们会在确认后改变整个购物车。
- `/cart`：各行和客户的价格、每个 hold 剩下的时间、改数量、删除一行、重新占用过期的行，以及把整个购物车移到另一个分店或时段。订单从一个显示客户总额的确认页下单；`PRICE_CHANGED` 的回答会显示新的总额让客户接受。没有得到回答的请求会用同一个 key 再发一次。已登录的客户在页头看到“Cart”。
- `/account/orders` 和 `/account/orders/{number}`：订单列表，以及一个订单，带取消按钮和规则，或者不能取消的原因。
- 产品页本身对每个访客都一样，仍然被缓存；它的 JSON-LD 仍不带价格，因为价格取决于分店和时段。
- 这些页面是 `noindex`，按每个访客渲染，和账户页面一样。整个流程可以只用键盘完成，axe 在这些页面上找不到严重问题。

**后台**

- 订单列表显示每个订单的来源并能按来源筛选（“Placed”：员工下的或在线下的），和其他筛选条件一样保存在地址里；订单页显示来源。
- 客户登录做的事件显示为“在线客户”和登录的名字。
- 分店看板标出在线订单。

**API**

- `GET /api/public/availability`，标签 `Public`。`/api/shop/cart*` 和 `/api/shop/orders*`，标签 `Shop`，在 `shop-customer` 后面。
- `GET /api/orders` 增加 `source` 作为筛选条件和每个订单的字段；`GET /api/orders/{id}` 和看板的订单增加 `source`。每个订单事件增加 `byCustomer`：客户的登录操作时为 true。

**测试**

- 单元：`AvailabilityBand`，`OnlineCancelRule` 的边界和跨夏令时变化的情况。
- 集成：档位和标价；购物车的 hold、20 件上限、占不到的分店或时段变化什么都不改、别的客户的 hold 不受影响；下单、`PRICE_CHANGED` 和 `NOT_AVAILABLE` 让购物车保持原样、同一个 key 只下一单；我的订单和别人订单的 404；规则内外的取消；加入新端点的隔离矩阵；员工订单测试不变。
- 并发：一名员工和五个客户同时为最后一件设备下单；恰好一单成功。并发 job（M3）把它和 hold 测试一起运行。
- 前台：预订面板、购物车和结账，以及订单页面。
- 端到端（`frontend/e2e/booking.e2e.ts`）：浏览、登录、选日期、加入购物车、下单、在 Mailpit 里读确认邮件，员工在后台取货；另一条路径在线取消。axe 检查预订面板、购物车、订单列表和一个订单。

**种子数据**：种子客户登录（M12）在 Auckland（种子数据的第一个分店）有一个已预留的在线订单，取货在一周后，所以仍然可以在线取消。

**退出标准**：端到端路径从前台下单一直跑到后台取货；并发测试表明最后一件设备不会被卖两次；可用性、购物车和订单的回答从不缓存；客户只能看到自己的订单；员工订单测试不改动全部通过；CI 是绿的。

## M14 支付与上线

**目标**：每个在线订单在 Stripe 测试模式下收一笔押金；把两个应用放到一个公网演示站点上，`main` 变绿后自动部署，可以回滚，出错时发出告警。这个里程碑是可选的，前后两半互不依赖。

有两步只能由项目负责人来做。项目负责人开一个 Stripe 账号，把它的测试密钥交给运行环境；密钥从不进仓库。项目负责人还要选定托管方案并同意它的费用。在那之前，云上不建任何东西，也不产生任何费用；CI 从不需要 Stripe 密钥。

**数据**

| 表 | 变化 |
| --- | --- |
| Payments | Id、OrderId（唯一：一个订单一笔押金）、Amount、Currency、Status（`Pending`、`Paid`、`Expired`、`Refunding`、`Refunded`、`RefundFailed`）、Provider（`Stripe` 或 `Fake`）、SessionId（有值时唯一）、CheckoutUrl、PaymentIntentId、PayBy、PaidAt、RefundedAt、RefundAttempts、NextRefundAt、LastError、RowVersion、审计列 |
| PaymentWebhookEvents | EventId（主键）、Type、ReceivedAt：已经处理过的支付服务事件 |
| OrderEvents | 两种新类型 `DepositPaid` 和 `DepositRefunded`，加进对 `Type` 的检查约束 |

- 押金属于从 M14 起下的在线订单。员工的订单不收押金，M14 之前下的在线订单也没有押金：它们的客户照旧在分店付款。
- 金额只在服务器上，由纯规则（`DepositRule`）根据订单总额算出。

**押金：这家虚构公司的规则**

- 订单总额的 20%，四舍五入到分，最低为分店货币的 50，且从不超过总额。
- 在线订单下单时就是 `Reserved`，和 M13 一样，它的押金为 `Pending`。客户有 30 分钟付款（`PayBy`）。在此期间订单保留它的设备；不额外占住别的东西。
- 到 `PayBy` 仍未付的押金会取消它的订单，原因是“The deposit was not paid in time.”，押金变为 `Expired`。由一个每分钟运行的任务通过 `IOrderBooking.CancelAsync` 来做，所以设备的释放和任何取消一样。取消之前，任务先在支付服务那里让会话过期，使它不能再被支付，然后读取它：支付服务已经收到钱的会话改为记作已付。连不上支付服务时，订单等下一次运行。已经不是预订状态的订单（例如员工先取消了的）保持原样，只把押金变为 `Expired`。任务以客户的登录身份取消（`HttpCurrentUser.ActFor`），所以事件和审计字段记的是客户。
- 订单被取消时，已付的押金全额退还，无论是客户在线取消（在 M13 的规则之内）还是员工取消。同一个任务找出已取消订单的已付押金，把它们标为 `Refunding` 并退款，用支付服务的付款 ID 作为幂等 key（`refund-pi_…`）：演示环境的数据库重建后，付款自己的 ID 会从头开始，而支付服务会保留 key 一天。支付服务回答“处理中”的退款，等它的 `charge.refunded` 事件。假网关的付款即使在应用换成 Stripe 之后也由假网关退款，种子里的那笔就是这样；Stripe 的付款需要 Stripe 的密钥。每次运行每一步最多处理 20 笔押金，每笔在它自己的事务里；同时被改动的押金（例如被 webhook 改动）留给下一次运行。失败的退款从 1 分钟开始重试，每次翻倍直到 1 小时，共 10 次，和邮件 outbox 一样；之后变为 `RefundFailed`，并在后台显示。
- 总额剩下的部分在分店取货时支付。订单页面显示押金和剩下的金额。
- 自动取消和押金的事件记作下单的那个登录所为：这是客户的钱，也是客户的订单。事件的数据说明是什么引起的。

**押金如何支付**

```mermaid
sequenceDiagram
    actor C as 客户
    participant S as 前台
    participant A as API
    participant P as Stripe（测试模式）
    C->>S: 下单
    S->>A: POST /api/shop/orders
    A->>P: 为押金创建 Checkout Session
    A-->>S: 201，订单和押金的付款地址
    S->>P: 客户在 Stripe 的页面上付款
    P-->>S: 回到 /account/orders/{number}
    P--)A: POST /api/hooks/stripe（checkout.session.completed，已签名）
    Note over A: 验签，跳过已处理的事件，<br/>把押金记为已付，写入 DepositPaid
```

- 订单和它 `Pending` 的押金在 M13 的事务里保存；会话在事务之后创建，所以订单的行被锁住时不会调用支付服务。如果连不上支付服务，订单照样成立，它的回答里没有付款地址，订单页面提供再次付款。
- 会话在 `PayBy` 过期；如果这比创建后 31 分钟还早，就在创建后 31 分钟过期：Stripe 允许的最短时间是 30 分钟，多出的一分钟让慢一点的请求也不超出。无论哪种情况，任务都会在 `PayBy` 让它过期。

**支付网关**

- 新的 Payments 模块里的 `IPaymentGateway`：按金额、货币、客户邮箱、返回地址和过期时间，带一个幂等 key 创建 Checkout Session；读取会话；让会话过期；带一个幂等 key 为一笔付款退款；把 webhook 的请求体和签名变成一个事件，或者拒绝它。
- `StripeGateway` 使用 Stripe 的 .NET 库，`Payments:Stripe:SecretKey` 和 `Payments:Stripe:WebhookSecret` 来自运行环境。卡号从不经过 API 或前台：客户在 Stripe 自己的页面上付款。它的单元测试把请求发给一个替代 Stripe API 的替身，从不发给 Stripe。
- `FakeGateway` 用于开发、CI、端到端测试，以及演示环境拿到密钥之前。它的付款页面是前台的 `/fake-checkout/{session}`，通过 API 付款或放弃。假网关用 Stripe 的签名方式和它自己的密钥给事件签名，再交给 webhook 的代码处理，验签也包括在内。它把会话放在内存里：API 重启后，未付的假会话就没了，它的押金可以从订单页面重新支付。
- `Payments:Provider` 选择网关；不设置时为 `Fake`。每次启动都检查设置：`Stripe` 需要一个测试模式的密钥（`sk_test_` 或 `rk_test_`）和 webhook 的密钥（`whsec_`）；Production 环境拒绝 `Fake`，构建时生成 OpenAPI 文档的那次启动除外。

**Webhook**

- `POST /api/hooks/stripe` 不需要登录，不在 `/api/shop` 之下，也不受公共限流；它不在 OpenAPI 文档里，因为应用的客户端都不调用它。它读取原始请求体（最多 256 KB），用当前所选网关的签名密钥检查 `Stripe-Signature` 头，按应用的时钟前后各允许五分钟误差；签名错误或缺失，或者签名正确但内容不是事件，都返回 400 `BAD_REQUEST`。
- ID 已经在 `PaymentWebhookEvents` 里的事件返回 200，什么都不改，所以重复投递只处理一次。事件的行和它带来的改动写在同一个事务里。
- `payment_status = paid` 的 `checkout.session.completed` 把押金记为已付，并写入 `DepositPaid`。它的金额和货币必须和付款记录一致，否则记录日志、不做处理。已取消订单收到的付款也照样记录，随后由任务退款。
- 全额退款的 `charge.refunded` 把已付的押金记为已退，并写入 `DepositRefunded`，不管是任务退的，还是有人在 Stripe 的控制台里退的；部分退款什么都不改。其他类型的事件、应用不认识的会话和扣款，以及 live 模式的事件，都记录后忽略。
- `DepositPaid` 和 `DepositRefunded` 不改变订单的状态。它们的数据包括押金和起因，后台的订单历史把它们显示为“Deposit paid”和“Deposit refunded”。
- 测试付款页面付款时，假网关交出它的事件。如果记录失败，任务到押金的期限读取会话时会发现它已付。

**API**

- `POST /api/shop/orders` 的回答和 M13 一样，订单多带一个 `deposit`：金额、状态、`payBy`、`paidAt`、`refundedAt`、还能付款时的付款地址，以及 `payAtBranch`，即总额剩下的部分。
- `GET /api/shop/orders` 和 `/{number}` 带同样的 `deposit`；没有押金的订单为 `null`。
- 押金为 `Pending` 且还没到 `PayBy` 时，`POST /api/shop/orders/{number}/deposit` 返回带付款地址的押金，没有会话或上一个已过期就新建一个；否则返回 409 `INVALID_TRANSITION`。没有押金的订单返回 404，连不上支付服务返回 503 `PAYMENT_UNAVAILABLE`。
- `GET /api/orders/{id}/deposit` 给能看到这个订单的员工用，由 Payments 模块提供，所以员工的订单回答不变：押金不带付款地址，带支付服务、`changedAt`（最后一次改动的时间），以及退款的尝试次数、下次重试时间和最后一次错误；没有押金或用户看不到的订单返回 404。
- `GET /api/shop/fake-checkout/{session}` 和 `POST /api/shop/fake-checkout/{session}/pay` 只在假网关开启时响应，也只回应这笔押金所属的客户登录（押金的 `CreatedBy`）；其他会话一律 404。它们放在 `/api/shop` 下，因为前台只转发 `/api/public` 和 `/api/shop`，而且只有后者带上客户的 cookie。放弃付款就是一个回到订单的链接：会话保持打开直到过期，和 Stripe 的一样。
- 下单和取消保留 M13 的回答和错误。

**邮件**：确认邮件写明押金、付款期限，以及在分店还要付多少。取消邮件在在线取消时发送，现在自动取消也发送；它写明原因，并说明已付的押金如何退还：退回付款用的卡，银行最多可能要 10 天才显示。任务的这封邮件由 Shop 模块通过 Payments 模块的 `IDepositNotices` 来写，因为 Payments 模块不调用 Shop 模块。

**前台**

- 下单后，如果付款地址是 http 或 https 地址，购物车页面就把客户送到那里；否则送到订单页面。客户回到自己订单的页面（`?paid=1`），webhook 到达后页面显示押金已付；在那之前，页面显示正在确认付款，并每 2 秒再读取一次订单，共 5 次。
- 押金待付时，订单页面显示付款期限和一个“Pay the deposit”按钮。
- 假的付款页面（`/fake-checkout/{session}`，不让搜索引擎收录）清楚地写明它是测试页面，有“Pay”按钮和“Cancel and go back”链接。

**后台**

- 在线订单的页面显示它的押金：金额、状态及其变化时间、在分店还要付多少，以及失败退款的尝试次数和最后一次错误，并提醒员工在支付服务的控制台里退款、告诉客户。M14 之前下的在线订单显示它没有押金。
- 自动取消和押金的事件显示在订单的历史里。

**上线**

| 方案 | 什么跑在哪里 | 每月费用（2026-12-08 查询） | 优缺点 |
| --- | --- | --- | --- |
| A. Azure Container Apps 加 Azure SQL Database | 两个镜像跑在 Consumption 计划上，前台空闲时缩到零，API 一直在线；数据库用 Azure SQL 的免费额度；Australia East，如果 New Zealand North 两者都提供就用它 | 不超出免费额度时约 NZ$0 到 NZ$10（指前台和数据库；一直在线的 API 高于此数，见下文）（应用每月 180,000 vCPU 秒和 360,000 GiB 秒；数据库每月 100,000 vCore 秒和 32 GB）。镜像来自 GitHub 的容器镜像仓库，所以不需要 Azure 的镜像仓库 | 托管的数据库和证书，离新西兰近，演示流量下几乎免费。空闲之后的第一次访问要等应用和暂停的数据库启动；超出免费数据库的额度后，除非付费，它会暂停到下个月 |
| B. 一台小虚拟服务器 | 在一台服务器上跑 compose 文件，例如 Hetzner 的 CX33（4 个 vCPU，8 GB），SQL Server Express 跑在容器里 | 含 IPv4 地址约 €9（NZ$18）；2026 年涨过价，有些规格有时售罄 | 演示和本地运行的方式一样，一直在线，固定价格最便宜。由项目负责人给服务器打补丁、做备份、管理证书；最近的区域是新加坡和美国 |
| C. Fly.io | 两个镜像和容器里的 SQL Server，各是一个 Machine，数据库用一个卷，放在悉尼 | 约 US$25 到 US$35（NZ$45 到 NZ$60）：内存每 GB 每月约 US$6，SQL Server 需要 2 GB | 离新西兰近，部署和回滚简单。SQL Server 在那里不是托管数据库，而且是三者中最贵的 |

价格是 2026-12-08 查到的各家税前标价；价格会变，所以项目负责人选择时会再查一次。推荐 A：演示流量下费用接近零，而且数据库是托管的。

项目负责人选定并同意费用之后，下面按方案 A 来写；选了别的方案，要先改设计的这一部分。

- **基础设施即代码**：云资源是 `infra/` 里的 Bicep 文件，部署到澳大利亚东部（如果新西兰北部提供全部服务就用它）的一个资源组。`az deployment group what-if` 在部署之前显示一次改动会创建什么；项目负责人读过之后，第一次从自己的机器部署；在此之前不存在任何资源。文件里没有机密：数据库密码、Stripe 密钥和各种 token 是安全参数，只在托管平台的机密存储里设置一次。文件里还有一个预算告警，额度是项目负责人同意的费用。CI 检查这些文件能构建且没有 lint 警告（`az bicep build`、`az bicep lint`），不需要登录 Azure。第一次部署先创建除应用和作业之外的一切（`deployApps` 为 false），因为还没有镜像；构建并推送镜像之后，再部署第二次来创建应用。步骤在 `infra/README.md` 里。
- **运行什么**：三个 Container Apps（应用、前台和 Mailpit），一个重置演示数据的 Container Apps 作业，一个放商品图片的 Azure Files 共享（挂载在 `/data/images`），Azure SQL Database，以及 Application Insights。镜像来自 GitHub 的容器镜像仓库。API 始终保持一个副本运行，而且不超过一个：取消未付订单的作业、退款作业、邮件发件箱和 SignalR 都在它里面运行，缩到零会让它们停下，第二个副本会让它们跑两遍。应用跑在平台的代理后面，代理会设置客户端地址和协议，所以 API 带着 `ASPNETCORE_FORWARDEDHEADERS_ENABLED` 运行；限流因此统计真实的客户端。前台可以缩到零。Application Insights 及其告警随监控一起加入。因为 API 一直在线，它的费用高于表中缩到零的数字；项目负责人同意之前，要用服务商的计算器和 `what-if` 核对。
- **部署**：`main` 上的 CI 变绿后，一个 workflow 用 GitHub 的 OIDC 身份登录 Azure（不保存密码），构建应用和前台的镜像，用提交号打标签，推送到 GitHub 的容器镜像仓库，单独一步运行数据库迁移（应用镜像的 `migrate` 命令，在一个 Container Apps 作业里：它应用待执行的迁移然后退出，在任何环境都能运行，再运行一次什么也不改；部署的应用运行时关闭 `Database__MigrateOnStartup` 和 `Seed__OnStartup`），然后把应用切到新镜像，作为一个新的修订版本。任何一步失败，应用都保留旧修订版本；回滚就是重新部署上一个提交的标签。
- **演示数据**每晚由一个定时的 Container Apps 作业重置，它运行应用镜像的 `reset` 命令，它只在 Demo 环境运行：先迁移，在一个事务里清空每张表（迁移历史和 cookie 的密钥除外，所以已登录的访客保留会话；审计日志拒绝删除的触发器只在这个事务里关闭），然后重新写入种子数据。它从不删除数据库。种子会重新写入它的图片；访客上传的图片留在共享里，不再被引用。
- **邮件**从不离开演示环境：应用通过 SMTP 把邮件发给 Mailpit 应用，只有应用能连到它。它的网页只在设了项目负责人的密码之后才对互联网开放。
- **搜索引擎**被告知不要收录演示站点：`robots.txt` 禁止一切，每个页面都带 `noindex`，由前台的 `NO_INDEX=true` 打开（不设置就是关闭）。
- **监控**：应用的 `/api/health/live` 和 `/api/health/ready`（数据库有响应；没有响应时 5 秒内返回 503），不进 OpenAPI 文档和链路追踪，以及前台的 `/health`（它不读 API），平台的探针使用它们；链路追踪和指标经 OpenTelemetry 导出到 Application Insights；出错告警，再加一个从外部发起的可用性测试，站点不响应时几分钟内发邮件告警给项目负责人。
- **机密**：连接字符串、种子密码、Stripe 密钥、前台的 token 和重新验证的密钥放在托管平台的机密存储里，从不进仓库或镜像。

**测试**

- 单元测试：`DepositRule`（20%、最低额、总额低于最低额、取整）；webhook 的签名检查（正确的签名、错误的密钥、过旧的时间戳、改过的请求体）。
- 集成测试：下一个在线订单会通过假网关创建一笔待付押金和一个会话；支付服务出错时订单照样成立，押金之后还能再付；webhook 的签名、重复事件只处理一次、已付的押金和它的事件；金额不一致的事件不做处理；任务在 `PayBy` 取消未付订单并释放设备，以及最后一刻付了钱的会话改为记作已付；在线取消和员工取消后的退款，失败的退款重试后变为 `RefundFailed`；启动时拒绝错误的设置；员工的订单和回答不变。
- 前台：下单后跳到付款地址，付款确认中和已付时的订单页面，“Pay the deposit”按钮，以及假的付款页面。
- 端到端，用假网关：预订，在假页面上付押金，在前台和后台看到它已付；在线取消，看到押金已退。30 分钟自动取消用集成测试的时钟来测，因为端到端测试拨不动应用的时钟。
- 有了项目负责人的测试密钥后，一个本地脚本（`scripts/stripe-demo.sh`）用 Stripe 公布的测试卡，在 Stripe 测试模式下跑同样的预订，由 Stripe CLI 转发 webhook。CI 不运行它。它以种子里的客户登录，通过 API 下单，打印要去付款的地址，等 webhook，然后取消订单并等任务退款；`--check-with-fake` 用假网关跑同样的步骤，不需要 Stripe 就能检查脚本本身。退款的端到端测试最多等两分半钟，等每分钟运行一次的任务。

**种子数据**：种子里的在线订单（M13）有它的押金，下单四分钟后通过假网关付清。

**退出标准**：付款、webhook、未付订单的取消和退款都有测试，CI 不需要 Stripe 密钥。项目负责人在 2026-12-10 暂停了上线，那时健康检查、`migrate` 和 `reset` 命令以及 Bicep 文件已经做好，上线的标准移到了“Going live (deferred)”里程碑：项目负责人选定托管平台后，`main` 变绿就自动上线，可以回滚，站点出错时发出告警，云上费用在项目负责人同意的范围内。上面“上线”部分描述的都是这项被推迟的工作。

## M16 结算

**目标**：补上订单的钱的闭环。还车之后，员工加上客户在租金之外还欠的钱（设备损坏、清洁），在分店收款或退款，然后开出发票并关闭订单。M14 的押金是在线订单的第一笔付款，M16 是用掉它的地方。钱仍然不会真的移动：员工在分店收的钱只是一条记录，Stripe 仍然只用测试模式。

**Billing 模块。** 新模块 `Billing` 保存附加费用、分店收到的付款和发票。它调用 Orders 模块，并读取 Payments 模块的押金，所以依赖箭头是 `Billing → Orders` 和 `Billing → Payments`。Shop 模块为客户一侧读取 Billing（`Shop → Billing`：客户自己订单的结算和发票），并实现 `IInvoiceNotices`。Orders 不能反过来调用它，所以关闭订单通过 Orders 定义、Billing 实现的一个端口 `IOrderSettlement` 完成，就像 Payments 的 `IDepositNotices` 由 Shop 实现一样。`close` 动作在它自己的事务里调用它。

**数据**

| 表 | 列 |
| --- | --- |
| OrderCharges | Id、OrderId、Type（`Damage`、`Cleaning`、`Other`）、Description、AssetId（可选，订单里的一台设备）、Net、TaxRate、Tax、Total、审计列 |
| OrderPayments | Id、OrderId、Kind（`Payment`、`Refund`）、Method（`Cash`、`Card`、`BankTransfer`）、Amount、Reference（可选）、At、TakenBy；只能插入 |
| Invoices | Id、OrderId（唯一）、Number（唯一）、IssuedAt、Currency、TaxRate、OrderNumber、CustomerCode、CustomerName、BranchCode、BranchName、Lines（JSON）、ChargeLines（JSON）、Gross、Discount、Subtotal、HireTax、ChargesNet、ChargesTax、Total、DepositApplied、PaidAtBranch、RefundedAtBranch、WrittenOff、WriteOffReason；只能插入。数据库检查各项合计，以及 `Total − DepositApplied − PaidAtBranch + RefundedAtBranch − WrittenOff` 为零 |
| InvoiceCounters | RegionId、Last：一个区域用过的最后一个发票号 |
| OrderEvents | 五个新类型：`ChargeAdded`、`ChargeRemoved`、`PaymentTaken`、`RefundGiven` 和 `WrittenOff`，加进对 `Type` 的检查 |

- 金额是 `decimal(19,2)`。附加费用的税是它的净额乘以订单的税率，按“远离零”舍入到分，税率复制到附加费用上，就像订单复制税率一样。客户折扣只用于租金，从不用于附加费用。
- `OrderPayments` 和 `Invoices` 像审计日志一样只能插入：触发器拒绝一切更新和删除，拦截器拒绝保存这样的修改。付款记错了就退款；发票开错了用红字发票更正（M21）。
- 晚还不需要单独的附加费用。M5 在还车时已经按实际时段计价，所以多留的时间按订单的费率多算几天。

**余额，这家虚构公司的一条规则**

`SettlementCalculator` 是纯函数：输入是订单总额、附加费用、已付的押金，以及分店收的付款和退款。

- `Balance = Total + Charges − Deposit − Payments + Refunds`，其中 `Total` 是订单总额（M5），`Charges` 是附加费用合计的和，`Deposit` 是押金状态为 `Paid` 时的押金金额，否则为零，`Payments` 和 `Refunds` 是两种记录各自的和。
- 余额为正，是客户欠的；为负，是分店欠客户的；为零，已结清。
- 只有余额为正时才接受付款，且不超过余额；只有余额为负时才接受退款，且不超过余额的绝对值。所以订单永远不会多收，也不会退还没付过的钱。
- 一切都用订单的币种，从不在浏览器里计算。

**规则**

- 附加费用只在订单处于 `Returned` 时添加和删除，由在订单所属分店工作的员工、订单所在区域的区域经理和管理员操作。损坏费用可以指向这个订单里还车时标为 `Damaged` 的设备。金额大于 0 且不超过 100,000；说明为 1 到 200 个字符。
- 付款和退款可以在订单处于 `OnRent` 或 `Returned` 时记录，操作的人相同。`OnRent` 时的付款是预付，抵扣最终的余额。
- `close`（Returned → Closed）要求余额为零。否则返回 409 `UNSETTLED`，带上余额，什么都不做。订单所在区域的区域经理或管理员，可以带上 `writeOff` 和原因（1 到 200 个字符）关闭一个仍欠钱的订单：余额变成一条 `WrittenOff` 事件，发票里也记录它。分店欠客户的余额不能核销，必须先退款。
- 发票与关闭在同一个事务里生成。号码是 `<RegionCode>-INV-<000000>`，每个区域连续无间隔：关闭时用 `MERGE ... WITH (HOLDLOCK)` 取得该区域在 `InvoiceCounters` 的那一行，事务结束前一直持有它，所以同一区域的两次关闭排队，失败的关闭不占用号码。（订单自己的号码来自 `SEQUENCE`，可以有间隔；发票的不行。）
- 发票复制它需要的内容：客户、各行及其费率和明细、附加费用、各项合计、已抵扣的押金和分店已收的钱。之后改价格表、客户或产品，都不会改变任何发票。
- M16 之前关闭的订单没有发票，它的页面会这样说明。

**API**

- `GET /api/orders/{id}/settlement`：订单总额、附加费用、押金（金额和状态）、付款和退款、余额，以及调用者能否核销。在调用者范围之外是 404。
- `POST /api/orders/{id}/charges`（`type`、`description`、`amount`、可选的 `assetId`）和 `DELETE /api/orders/{id}/charges/{chargeId}`。
- `POST /api/orders/{id}/payments`（`kind`、`method`、`amount`、可选的 `reference`，最多 100 个字符）。
- 这三个都需要 `If-Match`，在同一个事务里写一条事件，并让订单有新的版本，和订单动作一样，返回结算信息。添加附加费用和记录付款接受 `Idempotency-Key`；删除附加费用不接受，因为重复发送时已经没有东西可删。
- `POST /api/orders/{id}/close` 接受可选的 `writeOff`（带 `reason`）。余额不为零又没有它，是 409 `UNSETTLED`。
- `GET /api/orders/{id}/invoice`：发票，订单没有发票则 404。`GET /api/shop/orders/{number}/invoice`：客户自己已关闭订单的同样内容；别的客户的订单和没有发票的订单都是 404。
- 员工的订单答复不变。新的错误：409 `UNSETTLED`；状态不对时的附加费用或付款是 409 `INVALID_TRANSITION`；金额超过余额是 `amount` 上的字段错误。

**邮件**：订单带发票关闭时，客户通过发件箱（M12）收到一封“Your invoice”邮件，带有前台上发票的链接。

**后台**

- 租出中、已还车或已关闭的订单显示 Settlement 区块：租金总额、附加费用、已付的押金、分店收到的和退还的，以及余额，都是带币种的钱。
- “Add charge”、“Take payment”，以及余额为负时的“Give refund”会打开对话框；订单在已还车状态时，附加费用可以删除。
- “Close and invoice”先显示余额。余额仍欠着时，有权限的人可以“Write off”，并填写原因。
- 发票有自己的页面 `/orders/{id}/invoice`，带打印样式，所以浏览器自己的打印就能做出纸质或 PDF 副本。不加 PDF 库。

**前台**：客户已还车或已关闭的订单显示它的附加费用和余额（API 返回的订单上的 `settlement`，还车之前为 null），已关闭的订单链接到 `/account/orders/{number}/invoice` 上的发票，同样可以打印。

**种子数据**：每家分店的两张已关闭订单都在分店付清并开了发票，其中一张在分店多付了 20.00 现金，差额已退还；已还车的订单有一笔税前 100.00 的费用（有设备损坏时是损坏费用，没有设备能送修时是清洁费），余额仍然欠着。种子里的发票由 `InvoiceIssuer` 生成，和关闭订单时一样。

**测试**

- 单元：用 FsCheck 对随机的订单、附加费用、押金和付款检查 `SettlementCalculator`（余额恒等式；附加费用的税按“远离零”舍入且加起来一致；付款和退款的上限；未付的押金不计入）；状态机里余额结清与否时的 `close`；发票号的格式。
- 集成：添加和删除附加费用（状态、范围、事件、版本、幂等、必须是标为损坏的设备）；付款和退款及其上限；有欠款时 `close` 被拒绝（409 `UNSETTLED`），欠客户钱时也被拒绝；区域经理和管理员的核销，员工得到 403；价格表变化后发票保持原来的数字；`OrderPayments` 和 `Invoices` 拒绝更新和删除。
- 并发：同一区域同时二十次关闭，发票号是 1 到 20 没有间隔；中途失败的关闭不留间隔；两笔付款争抢余额的最后一部分，只有一笔成功。
- 授权：别的分店的员工得到 404；客户的登录被所有员工端点拒绝，并且只看得到自己的发票；新路由加进隔离矩阵。
- 前台和后台（Vitest）：结算区块、对话框、`UNSETTLED` 和核销、发票页面。
- 端到端：一张有前台登录的客户的订单带着损坏的设备还车，加一笔附加费用，关闭时因有欠款被拒绝，付清余额，关闭订单，发票显示在屏幕上，客户的邮件到了 Mailpit，客户在前台看到发票。

**退出标准**：除了有记录的核销，订单有欠款时不能关闭；一个区域里每个发票号只用一次、没有间隔，并发时也一样；余额恒等式在随机输入上成立；端到端路径在 CI 里通过；员工订单的测试通过，只改动了关闭仍有欠款订单的那些。

## M17 报表

**目标**：让经理从系统已经记录的内容看到业务状况：哪些设备赚钱、开了多少发票、谁还欠钱。三份只读报表，每份都能导出 CSV。不写入任何数据；每个数字都来自 M5 到 M16 的表。有意思的地方是：对大量行的查询、同一个数字在 SQL 和在经过测试的代码里用一种方式算出来，以及一个不能把客户名字变成电子表格公式的文件。

**Reports 模块。** 新模块 `Reports` 只读。它可以通过其他模块公开的查询类型读它们的表，没有模块读它，所以箭头是 `Reports → Orders、Availability、Catalogue、Branches、Billing、Payments`。它没有自己的表。

**谁能读。** 区域经理读本区域的分店，管理员读所有分店；员工和客户得到 403，因为这些是管理报表。调用者范围之外的分店是 404，和其他地方一样。报表接受 `branchId`（一家分店），不传则是调用者可以读的所有分店。

**时间和钱。** 一个时段是分店自己时区里的两个日期，从第一个日期的开门到最后一个日期的结束（所以跨多家分店的报表按各分店自己的日子算）。钱从不跨币种相加：结果每种币种一块，同时有 NZD 和 AUD 分店的报表就有两块。金额是 `decimal(19,2)`，在数据库里求和，前端只显示。

**1. 利用率。** 每家分店的每个产品：*可用设备日*、*出租设备日*以及它们的比值。

- 一台设备在某天可用，指它那天 `InService`，且不在维护占用或维修中（M3、M8）。状态变更记在 `AssetStatusChanges` 里，所以答案是针对所问的时段，而不是设备今天的样子。
- 出租设备日来自订单占用（M3），裁剪到时段内：时段之前开始的占用只算时段内的天数，提前还车结束的占用算到实际还车（M5、M8）。调拨和维护占用不算出租。只在资产可用的时间里才计出租，资产从购入当天起算，所以出租的时间永远不超过可用的时间。
- `UtilisationCalculator` 是纯函数：输入时段、每台设备的可用区间和每个占用的区间，输出每个产品的两个数字。它使用 M3 的区间代码（`BookingOverlap`），不用 `DbContext` 也不用时钟，并用 FsCheck 测试：出租不会超过可用，把时段裁成两半得到两半之和，空时段得到零，时段之外的占用不计入。
- 比值是 `出租 / 可用`，什么都不可用时为 null。它在 API 里计算并作为 decimal 发送；浏览器不做除法。

**2. 收入。** 开出的发票（M16），按发票 `IssuedAt` 在分店时区里的月份、按分店，租金还按产品分类。附加费用单独一行，按类型拆分。

- 收入是开出的发票的税前金额：`Subtotal` 和 `ChargesNet`。税显示在旁边，不计入收入。订单在关闭时算收入，不是在付款时。
- 同时给出同样月份里在分店收到的钱（按付款方式）和核销的钱，来自 `OrderPayments` 和发票的 `WrittenOff`。
- 按分类的租金读每张发票的行副本（`Lines`，JSON），所以之后改名或换了分类的产品不会改变过去的月份。发票复制的是 SKU 和名称，不是分类，所以 M17 让此后开出的发票在行副本里加上分类名；更早的发票的行放在“未记录”下。（这改动了 `InvoiceLine`；发票只能插入，所以不回填。）

**3. 应收款。** `Returned` 或 `OnRent` 且余额大于零的订单，以及被核销的已关闭订单，附带欠款的账龄。

- 账龄是从订单实际还车（仍在外面时是计划还车）起算的天数，按分店时区，分为 0 到 7、8 到 30、31 到 60 和 60 天以上几档。每一档按币种合计余额。
- 余额是 `SettlementCalculator` 的，由 `SettlementCalculator` 本身计算，也就是结算接口背后的代码，所以报表和订单页不会不一致。它需要的数据（费用、已付的押金、分店收取和退还的钱）按分店对所有未结订单一次读出，而不是一张一张读，这是报表在大数据量下保持快速的原因。有测试检查报表的合计等于各订单结算余额之和。已核销的订单按发票上核销的金额列出。
- 它列出每张订单的客户、分店、账龄和余额，新的欠款排在后面，并链接到订单。

**API**

- `GET /api/reports/utilisation`、`/revenue` 和 `/receivables`，带 `from` 和 `to`（日期；应收款不需要），可选 `branchId`，以及 `Accept: application/json`（默认）或 `text/csv`。
- 超过 366 天的时段、`to` 早于 `from`、或调用者范围之外的分店，得到带字段错误的 400 或 404；调用者可以读但没有数据的分店得到空的块。
- 列出行的 JSON 结果分页（应收款、按产品的利用率：每页 100 行）；合计始终是全部的，不只是这一页。

**CSV 导出**

- `text/csv; charset=utf-8`，带字节顺序标记，让电子表格按 UTF-8 打开，有表头行、CRLF 换行、`Content-Disposition: attachment`，文件名包含报表和时段。读到一行就写一行，不在内存里先拼好。
- 单元格包含逗号、引号、换行或首尾空格时加引号，引号双写。以 `=`、`+`、`-`、`@`、制表符或回车开头的单元格前面加一个单引号，这样电子表格不会把客户名字当公式运行。负数不是文本：金额写成数字，不加这个引号。`CsvWriter` 是纯函数，并用 FsCheck 测试：不论单元格是什么，用 CSV 读取器读回文件得到这些单元格（除了加上的那个单引号），并且没有不带引号的单元格以公式字符开头。
- 导出的合计和屏幕上相同，限制也相同（366 天）。利用率和应收款导出所有行，而不只是当前页。收入是一张表，带一个 `Section` 列（`Total`、`Month`、`Branch`、`Category`、`Charge`、`Payment`），每一节只填适用的数字。
- 后台用 `fetch` 和 `Accept: text/csv` 以同样的筛选下载 CSV，因为普通链接发不出这个请求头。OpenAPI 文件只描述 JSON 答复。

**后台。** 菜单里为有权读取的人提供“报表”区域。每份报表的筛选（分店、时段）都在地址里，所以报表可以被链接；有表格、“下载 CSV”按钮，利用率和收入每一行有一根用纯 CSS 画的条（不增加图表库）。金额带币种显示，每种币种一张表。结果为空时会这样说明。

**种子数据和规模。** 种子在运行前的十周里每周都有一张已关闭并开了发票的订单（所以每家分店有十二张已关闭订单，每三周有一张两行的，每四周有一张退还多付款项的），所以一个月的收入比 M16 每家分店的两张已关闭订单要多。`seed-large` 为每张已关闭的订单开发票并记一笔刷卡收款，按各区域的计数器编号，这样收入可以在大数据量下测量。大种子数据（约 100,000 个占用）是测量查询的地方。

**性能。** 每份报表的查询都像 M7 那样，在大种子数据上测量加索引前后，设计记录这些数字。目标是：一个季度的数据，一家分店的中位数低于 300 毫秒，所有分店低于 1.5 秒。如果要加索引，放在一个迁移里，附上要求它的执行计划。报表不缓存：刚关闭订单的经理期望马上看到它。

**实测。** 在大种子数据上（10,000 台资产、100,168 个预订、79,423 张订单、一个季度内 43,761 张发票、3,101 张欠款或已核销的订单），Release 构建，预热 10 次后计时 10 次，周期为截至今天的一个季度：利用率一家分店的中位数为 101 毫秒，七家分店全部为 1,150 毫秒；收入为 164 毫秒和 912 毫秒；应收账款为 56 毫秒和 371 毫秒。全部在目标之内，没有添加索引。应收账款的第一版查询对每张订单逐一读取结算，一家分店用了 2.7 秒，全部分店用了 12.3 秒；现在每种数据（费用、押金、分店收款）对所有未结订单各用一次查询读出，再在内存里用 `SettlementCalculator` 计算，计算器是同一个，并且有测试检查报表的总额等于结算接口各余额之和。`seed-large` 现在为每张已关闭的订单开发票并记一笔刷卡收款，这样收入报表可以在大数据量下测量。

**测试**

- 单元：如上所述，用 FsCheck 测试 `UtilisationCalculator` 和 `CsvWriter`；账龄档位的边界（第 7 和 8 天、30 和 31 天、60 和 61 天）在随机日期上的表现；应收款合计的恒等式。
- 集成：每份报表对照通过 API 建出的订单（利用率用一次出租加部分还车，收入用带附加费用和核销的已关闭订单，应收款用欠款订单）；一个被时段切开的占用；一台在时段内维修了一部分时间的设备；发票开出后改了分类的产品；两种币种；每条路由的范围矩阵（管理员、本区域经理、其他区域经理、员工、客户、未登录）；CSV 的头、字节顺序标记，以及客户名为 `=HYPERLINK(...)` 的订单。
- 前端（Vitest）：地址里的筛选、表格、每种币种一块、空状态、下载链接。
- 性能：`scripts/measure.sh` 给三份报表计时；设计记录中位数。
- 端到端：经理登录，打开每份报表，改变时段，下载 CSV，其前几行与屏幕一致。

**退出标准**：三份报表与它们所依据的订单页和发票一致（测试用结算接口和报表分别算出同一个数字）；测试证明不能通过 CSV 植入电子表格公式；大种子数据上的中位数达到目标，否则设计说明原因；范围矩阵通过；CI 是绿的。

## M18 找设备

**目标**：帮访客找到需要的设备，并在决定之前看到价格。店面站点（M11、M13）在访客选好产品、分店和日期之后，已经能显示可用档位和标价，目录接口也已经能按名称搜索；缺的是通向这些的路。价格只有选过之后才在产品页出现。搜索只能在一个分类里用，而且不是每个页面都有搜索框。访客不能问“下周末汉密尔顿有什么空着？”，被告知“没有”之后也无处可去。M18 补上这四件事。它不新增表，也不新增客户数据；它读取 M3、M4、M9、M13 已经知道的东西。

**保持不变的部分。** 目录页保持缓存、对每位访客相同（M11），所以任何取决于分店、日期或当前价格的内容，都像预订面板那样从浏览器读取。价格始终是标价（不含任何客户的折扣），在占用之前。空闲台数仍然只在内部：公众只看到档位（M13）。公开接口仍然匿名、限流、`no-store`。

**1. 目录上的价格。** 每个产品卡片和产品页显示“每天 NZ$xx 起”：访客所选区域的分店里，该产品最低的整日标价；没有选区域时看所有分店。

- `GET /api/public/rates?product=<slug>&product=...`（最多 50 个 slug）对每个产品答复每种币种下最低的日标价和对应的分店，没有价格表有该产品的价格时答复空。它通过 `IPriceCalculator` 读取与 `PriceCalculator` 相同的价格表（规则不复制第二份），只看启用的分店和产品。币种从不换算或互相比较：一个同时有新西兰元和澳元标价的产品各显示一行。
- 产品页的价格在页面加载后由浏览器读取；分类页对整页只发一个请求。读取失败时什么都不显示，不报错。
- 结构化数据仍然不带价格（M11），因为它是缓存的。

**2. 全站搜索。** 店面页头加一个搜索框，以及 `/search?q=`，列出所有分类里启用的产品，分页，并显示每个产品的分类和“起”价。

- 目录接口本来就支持不带分类的搜索；这里加上排序：名称以搜索文字开头的在前，然后是名称包含的，然后是描述包含的，再按名称。排序在查询中计算。
- 文字去掉首尾空白，最多 80 个字符，按文字匹配：`%`、`_` 和 `[` 只匹配它们自己，而不是任意字符（EF Core 的 `Contains` 会转义它们，有测试证明）。空搜索什么都不列，只显示热门分类。
- 搜索结果每次现读，并且不让搜索引擎收录（`noindex`）。

**3. 这些日期有什么。** 分类页和搜索页接受分店和时段（与预订面板相同的字段），然后显示每个产品在此时段的档位和价格，并可以隐藏档位为 `None` 的产品。

- `GET /api/public/availability/products?branch&from&to&product=...` 是 M13 接口针对一页产品的列表形式（最多 50 个 slug，与价格接口相同）：按请求的顺序，对每个产品答复一台的档位和一台在该时段的标价。产品的那一页由店面服务器像现在一样选出（按名称，或按搜索的排序），浏览器再请求它们的档位，所以分页和排序只有一份，缓存的页面对每位访客仍然相同。时段遵循 M13 的规则，并以同样的方式给出字段错误。这一页所有产品的空闲台数用一次查询数出，价格来自对分店价格表的一次读取（`IPricingService.ListPricesAsync`），像报价那样一次一台地计价，所以测试可以同时问两个接口并比较。
- 隐藏“没有”由浏览器在手头这一页上、档位已知之后完成，所以一页可能少于满页的产品数；页面会说明隐藏了几个。分页之前就过滤暂不做（见待定问题）。
- 选择保存在地址里，并带到产品页，预订面板从它开始。

**4. 答案是没有的时候。** 预订面板不再是死胡同，而是提供：同一产品同样日期在其他分店（附档位），以及同一分店取货时间前后各最多七天内，档位至少是 `Available` 或 `Few` 的时段。

- 纯函数的 `AlternativeFinder` 把档位当作数据，按天数的距离再按分店名返回最近的选项；它不接收 `DbContext` 也不接收时钟。测试：不会返回没有提供给它的选项，顺序稳定，什么都不空闲时什么都不返回。
- `GET /api/public/availability/alternatives?branch&product&quantity&from&to` 像 M13 的接口那样检查选择，最多返回五个替代方案：其他每家启用分店上相同的本地日期时间，以及同一分店把取货和还车一起前后移动 1 到 7 天。候选必须是允许的（分店在两端都营业，取货不在过去、也不超过 365 天之后）并且空闲台数够。同一分店移动后的各个时段，通过一次读取它的设备及其有效占用来计算整个范围（`ShiftedAvailability`，纯函数，用 M3 的冲突规则），而不是每天读一次；其他每家分店各读一次。只为选出的替代方案读取价格。每个替代方案是一家分店、一个与所选时段等长的时段（该分店偏移量下的时刻）、移动的天数，以及对所需数量的档位和标价。
- 替代方案只是建议：访客仍按 M13 的规则加入购物车，占用仍可能被拒绝。

**5. 回答问题的页面。** 几个一次写好的静态页：“租用怎么进行”（选择、预订、取货、还车、付款和发票，晚还按实际还车时间计价）和“押金与取消”（押金、占用保留多久、提前 24 小时的线上取消规则），从页脚链接。每个分店页链接顶层分类和“租用怎么进行”。每个页面都有标题、描述以及 Open Graph 和 Twitter 标签，产品有图就用它的图，否则用默认卡片（`public/og-default.png`）；站点地图列出新页面。

**性能。** 三个新的读取（价格、产品档位、替代方案）和搜索，都像 M7 那样在大种子数据上于加索引之前和之后测量，设计记录这些数字。目标是 24 个产品一页的中位数低于 150 毫秒，因为访客在等每一次读取。

**实测。** 在大种子数据上（60 个产品、10,000 台资产、100,168 个占用），Release 构建，预热 10 次后计时 10 次，在奥克兰、从一个周三到周五，并调高公开接口的限流以免被拒绝：一页 24 个产品的价格中位数为 11.9 毫秒（最慢 19.9 毫秒），它们在这些日期的档位和价格 18.3 毫秒（24.9 毫秒），一个产品的替代方案 77.6 毫秒（127.5 毫秒），搜索“excavator”8.9 毫秒（10.5 毫秒），什么都搜不到的搜索 7.9 毫秒（11.6 毫秒）。全部低于 150 毫秒的目标，所以没有加索引。替代方案最贵：它要读其他六家分店各一次、奥克兰的设备和占用一次（涵盖十四个移动后的时段），以及选出的五个的价格。目录只有 60 个产品，所以搜索是在一张小表上；随占用增长的是档位那一页的读取，而它只是一次查询。

**测试**

- 单元：如上用 FsCheck 测 `AlternativeFinder`；搜索排序的顺序；搜索文字的转义。
- 集成：价格取每种币种最低的日标价，忽略停用的分店和产品，没有价格的产品什么都不显示；价格表改动立即体现；产品列表的档位与 M13 接口对同一产品、分店、时段的答复一致（一个同时问两者的测试）；预订窗口之外的时段给出字段错误；一个在某分店已订满而在另一分店空闲的产品的替代方案；每个接口都匿名且 `no-store`；限流生效。
- 前端（Vitest）：“起”价及其失败；搜索框；日期和分店的选择保存在地址里；隐藏没有的产品；替代方案。
- 不用 JavaScript：分类页和搜索页仍然列出产品；价格、档位和替代方案需要 JavaScript，页面会这样说明。
- 无障碍：axe 对新页面通过；搜索框有标签，结果会被朗读。
- 端到端：访客从首页搜索一个产品，按分店和周末缩小范围，打开产品，在预订面板里看到相同的档位和价格；对订满的周末，选一个替代方案，它会让预订面板填上一个空闲的选择。它只读，所以购物车留给 M13 的测试。

**待定问题。** 在分页之前过滤掉“没有”，需要一次查询得到每个产品的空闲台数；如果大种子数据显示它很便宜，再作为以后的一步。客户登录后是否按他们自己的价格表显示“起”价也先不做：那会让缓存的页面取决于谁在看。

**退出标准**：访客从任何页面都能找到产品，在加入之前看到价格和是否空闲，没有时得到建议；产品列表的档位和价格与预订面板对同样选择的答复一致，由测试证明；没有哪个缓存的页面取决于访客；测得的中位数达到目标，否则设计说明原因；端到端路径在 CI 中通过。

## M19 提醒与保养

**目标**：从应用已经记录的东西往前看。现在它只会事后反应：客户忘了取货，还车晚了、分店要到看板上才知道，一台机器租到坏为止。M19 加两件盯着日历的事：给客户的取货和还车提醒邮件，以及一份保养计划，告诉分店哪些设备该保养了，并让它订下时间。它用邮件发件箱（M12）、后台服务（M3、M14）、维护占用（M3）和订单状态机（M5）；仅有的新表记录已发送的提醒；已保养的从维护占用读出。

**1. 提醒。** 后台服务 `ReminderJob` 按应用的时钟每 15 分钟运行一次，把邮件写入发件箱，并与说明它已经写了的记录在同一事务里。

- 三种，每种对一张订单最多发一次：`PickupTomorrow`（第一次取货在未来 24 小时内的 `Reserved` 订单）、`ReturnTomorrow`（计划还车在未来 24 小时内的 `OnRent` 订单）和 `ReturnOverdue`（比计划还车晚了 2 小时以上的 `OnRent` 订单）。已取消、已还或已关闭的订单什么都不收到；在窗口内下的或改过的订单立刻收到一次提醒。
- 纯函数的 `ReminderPlanner` 把订单当作数据（状态、时间、客户有没有邮箱、已发过什么）和当前时间，回答哪些提醒到期。它不用 `DbContext`，也不用时钟。它的测试（FsCheck）：同一订单和种类的提醒从不计划两次、不该提醒的状态什么都不计划、提醒只在它的窗口内出现（取货或还车前 24 小时，逾期提醒在计划还车后 2 小时），把到期的都发完后同一时刻不再有到期的。
- 新表 `OrderReminders`（OrderId、Kind、SentAt），(OrderId, Kind) 上有唯一键：作业的两个实例不会都发，后提交的失败并被忽略。邮件以 `Purpose = Reminder` 写入 `EmailOutbox`。
- 邮件说明什么和何时，按分店自己的时区：订单号、带地址和电话的分店、取货或还车时间、以及分店那天的营业时间。线上订单附指向前台订单的链接。逾期邮件说明该打给谁；它从不写明逾期费用，因为那是员工在还车登记时决定的（M5）。
- 提醒发给客户的邮箱（线上登录的邮箱，或员工记录的邮箱），有的话才发。没有邮箱的订单被跳过，订单页会说明。
- 员工在订单页看到发了哪些提醒、何时发的。`GET /api/orders/{id}/reminders` 回答发了什么（按分店的偏移量）、分店是否发提醒、客户有没有邮箱，凡能看这张订单的人都能读。分店可以关掉它们：`Branches.RemindersEnabled`，默认开，由管理员用 `PUT /api/branches/{id}/reminders` 加 `If-Match` 设置，与分店的其他设置一样；改动体现在分店的 `UpdatedBy` 和 `UpdatedAt`。邮件还给出分店那天的营业时间，线上订单则附指向前台订单的链接。

**2. 保养计划。** 租出去的设备按日历天数定期保养。

- `Products.ServiceIntervalDays`（null：没有计划；1 到 730），在编辑产品处设置（M2）。设备的*上次保养*是它最近一次已完成保养占用的结束时间，没有的话是它的 `AcquiredOn` 日期；当今天（按其分店时区）距上次保养至少过了间隔时，它就*到期*。
- 保养是 `Purpose = Service` 的维护占用（M3）；普通维护占用保持原样，不计入。保养完成指它的占用仍然有效且结束时间已过；结束前就被释放的不计入。
- 纯函数的 `ServiceDueCalculator` 把设备的购入日期、间隔和保养占用当作数据，回答上次保养、到期日和逾期天数。它的测试（FsCheck）：保养不会让设备更早到期，更长的间隔不会让设备更早到期，没有间隔的设备永远不到期。
- `GET /api/branches/{id}/service-due?within=<天数>` 列出现在或未来 `within` 天内到期的设备（0 到 60，默认 14），逾期最多的在前，附产品、标签、上次保养、到期日、逾期天数、通常的保养时长、已订下的从现在起的保养何时开始，以及设备现在为什么不能保养（`UnderRepair` 或 `OnRent`）。`POST /api/assets/{id}/service` 用与维护占用相同的代码订下占用，带开始、结束和备注，与订单冲突的时段像 M3 一样被拒绝并列出冲突。授权按分店，与维护占用相同。
- 后台在分店页加一个“待保养”标签页（该分店的员工可读，区域经理和管理员可订）：一张有逾期天数的表、一个“订保养”操作（建议明天上午 8 点起、该产品通常保养时长的时段，被占用时由 API 告知），以及分店看板上的一个计数。`Products.ServiceMinutes`（默认一天，1 到 10,080）就是这个通常时长。
- 维修中的设备被拒绝（`assetId` 的字段错误），租出中的与它的订单冲突，和任何占用一样；这样的设备列出并说明原因，已退役的设备根本不列。

**3. 测量与测试。** 到期列表是对一家分店所有设备及其占用的查询；在大种子数据（10,000 台资产）上与其他读取一起放进 `scripts/measure.sh` 测量，设计文档记录数字（目标：一家分店的中位数低于 300 毫秒）。作业按对大种子数据订单的一遍扫描来测。

**实测。** 在大种子数据上，Release 模式，先热身 10 次再计时 10 次，奥克兰的每台设备都已到期或逾期（种子给每个产品 180 天的间隔，周转时间短的产品为 365 天，设备购于 2019 年起）：到期列表在 14 天内的中位数为 69 毫秒，60 天内为 73 毫秒，目标是 300 毫秒，所以没有加索引。API 启动后第一次提醒运行遇到大种子数据窗口内的订单，处理了一批 100 张订单（排入 39 封邮件，61 张没有邮箱），记录了每条 SQL 时约 1.4 秒。没有邮箱的客户不记录任何东西，该订单下次运行时仍然到期；为免这样的订单占满每一批，一次运行会记住已看过的订单并请求其他订单，最多 20 批。`Reminders:IntervalMinutes`（默认 15）决定作业多久运行一次；端到端测试把它设为 1。

**测试**

- 单元：如上用 FsCheck 测 `ReminderPlanner` 和 `ServiceDueCalculator`。
- 集成：作业无论运行多少次，每种提醒只写一次，状态不对、不在窗口内、或分店关了提醒时不写；两个作业同时运行只发一封邮件；邮件里的时间按分店时区（悉尼的分店）；保养占用让设备不再到期，普通维护占用不会；批次很小时，没有邮箱的订单不会饿死排在后面的订单；被释放的保养不计入；到期列表限于该分店并按逾期天数排序；把保养订在订单上方被拒绝并列出冲突；每个新端点过角色矩阵（管理员、本区域经理、其他区域经理、本分店员工、其他分店员工、未登录）。
- 后台（Vitest）：“待保养”页及其预订、订单页上的提醒列表、分店开关。
- 端到端：种子里有一台设备已逾期未保养；管理员在分店的“待保养”标签页订下保养，该产品在那几个小时的空闲数减一，同一台设备不能在那段时间再订；一张明天取货的已预订订单在 Mailpit 里恰好收到一次提醒，之后作业再运行多少次也一样。

**退出标准**：每张订单每种提醒只发一次，不再需要提醒的订单从不发，由重复和并发运行作业的测试证明；设备按上述规则到期，到期列表在测试里与手工计数一致；订下的保养像任何维护占用一样在可用性里挡住设备；每个新端点通过角色矩阵；测得的中位数达到目标，否则设计说明原因；端到端路径在 CI 中通过。

## M20 维修

**目标**：把一台坏了的设备当作一项工作来管理。现在，还回来时有损坏的设备会进入 `UnderRepair`（M5），然后一直待在那里，直到有人手工改状态。除了一行原因之外，没有任何记录说明哪里坏了、已经停了多久、修它花了多少、客户有没有付钱。M20 把维修变成独立的记录：设备进入维修时打开，修好或报废时关闭，带着费用；再加一份报表，把维修费用与向客户收取的损坏费（M16）对照。它用到资产和它们的状态历史（M1）、验收（M5）、费用项（M16）、报表（M17）和 M19 的保养标签页；唯一的新表是维修表。

**1. 维修。** 一次维修属于一台设备，状态是 `Open` 或 `Closed`。

| 表 | 列 |
| --- | --- |
| Repairs | Id、AssetId、OrderId（除非由验收打开，否则为空）、Description、OpenedAt、OpenedBy、Status（`Open`、`Closed`）、Outcome（`Repaired`、`Retired`；打开时为空）、Cost（关闭前为空，也可以一直为空）、ClosedAt、ClosedBy、ClosingNote、RowVersion |

- 一台设备最多有一次未关闭的维修：在 `Status = Open` 的行上对 `AssetId` 建带过滤条件的唯一索引。同一时刻打开第二次维修的人会失败，得到 409 `CONFLICT`。
- 设备处于 `UnderRepair`，当且仅当它有一次未关闭的维修。两者在一个事务里一起改变，并写一行 `AssetStatusChanges`，原因是描述（打开时）或结案备注（关闭时）。
- 维修由验收打开，仍通过 `IAssetRepairs`，以订单和损坏备注作描述。也可以手工打开：`POST /api/assets/{id}/repairs`（描述最多 500 个字符），对象是在用且不在外租的设备，操作者为设备所在分店的员工、其区域的区域经理和管理员。已在维修或已报废的设备被拒绝（409 `INVALID_TRANSITION`）。
- `POST /api/repairs/{id}/close` 带 `If-Match`，接受结果、可选的费用（0 到 1,000,000，两位小数，用分店所在区域的币种，不含税）和最多 500 个字符的可选备注。`Repaired` 让设备回到在用，可由与能打开维修相同的人来做；`Retired` 让设备报废，与状态变更一样，只有区域经理和管理员可以。已关闭的维修不能再改，也不能重新打开；设备再坏就开一次新的维修。`PUT /api/repairs/{id}` 带 `If-Match`，用来更正未关闭维修的描述。
- M1 的状态接口不再把设备移入或移出 `UnderRepair`：它回答 409 `INVALID_TRANSITION` 并说明要用维修。在用设备直接报废不变。这取代了 M1 中“区域经理和管理员手工改状态”的那条规则。
- 迁移为每台已经在维修的设备打开一次维修，描述取其最近一次状态变更的原因，`OpenedAt` 取那次变更的时间；原因里提到的订单不去猜。
- 读取：`GET /api/branches/{id}/repairs?status=open|closed&page&pageSize`（未关闭的最早的在前，带设备、产品、描述、已打开天数、有订单则带订单；已关闭的最新的在前）、`GET /api/assets/{id}/repairs`（该设备的历史，最新的在前）和 `GET /api/orders/{id}/repairs`（它的验收打开的维修）。在该分店工作的人、其区域经理和管理员可以读。每次写入都按设备当前所在的分店检查，因为调拨会让设备换分店（M8）。
- 已停时间按分店时区的日历天数算，从打开那天到关闭那天或今天。

**2. 费用与客户已付的对照。** 纯函数的 `RepairRecoveryCalculator` 接受一次维修的费用和其订单上指向该设备的 `Damage` 费用项（M16），答复向客户收取的金额（它们的净额，不含税）、已收回的金额（两者中较小的）和未收回的金额（费用减去已收回）。没有订单、没有费用或没有损坏费用项的维修收回为零。它不用 `DbContext`，也不用时钟。它的测试（FsCheck）：收回的从不超过费用或收费，收回加未收回等于费用，收费更大不会让收回的变少，没有费用的维修没有可收回的。

**3. 维修报表。** `GET /api/reports/repairs?from&to&branchId` 和 `Accept: text/csv`，与 M17 的报表一样：对时段内（分店的日历天）关闭的维修，按分店的产品给出维修次数、设备停用的天数、费用、向客户收取的损坏费、未收回的金额和以报废结束的次数。合计在最前面，覆盖全部；行像利用率报表那样分页；金额每种币种一块。区域经理和管理员可以读，员工得到 403。仍未关闭的维修不计入任何一项，页面会说明还有几次未关闭。一次维修算在其设备现在所在的分店，每一行带着它的币种，所以合计是一个列表、每种币种一项，而行是一页。

**后台。** 分店页上的“维修”标签页（未关闭的维修及其天数、用来填结果、费用和备注的“关闭维修”对话框，下面是已关闭的）；分店看板上在 M19 的保养数量旁边加未关闭维修的数量；设备页上列出它的维修；订单页上列出它的验收打开的维修；状态对话框不再提供维修，改为“送修”。报表下的“维修”报表，筛选同样放在地址里，并有 CSV 按钮。

**4. 种子、测量和测试。** 按实际构建，种子为每台它种成维修中的设备、每台其订单还回时损坏的设备（其中一台的订单带损坏费用项）各开一次维修（已有几天），给约二十分之一的在用设备加上最近四个月内的一次已关闭维修（已修好，五分之四有费用），并给 M19 的设备加上保养历史：有保养间隔的产品中约四分之三的设备做过保养，时间在 75 天前到略超过间隔之间，使保养标签页里有到期的也有未到期的，而不是每台都逾期。报废的设备不种已关闭的维修。分店的维修列表和报表在大种子数据上与其他查询一起在 `scripts/measure.sh` 里测量（目标：中位数低于 300 毫秒）。

**测量结果。** 在大种子数据上（60 个产品、10,000 台设备、99,576 条预订），Release 构建，先预热 10 次再计时 10 次，在奥克兰：分店的未关闭维修中位数 7.8 毫秒（最慢 10.0），已关闭维修 7.9 毫秒（10.8），一个分店一个季度的报表 7.4 毫秒（9.2），所有分店 19.5 毫秒（22.7），目标是 300 毫秒，所以没有加索引。大种子数据自己不添加维修，所以这些读取是在开发种子的几十条维修上；这些读取按分店和状态过滤，表本身很小，因为维修只有坏掉的设备那么多。

**测试**

- 单元：`RepairRecoveryCalculator` 的 FsCheck，如上。
- 集成：验收一台损坏的设备恰好打开一次维修，设备处于 `UnderRepair`；打开和关闭让状态、状态历史和维修保持一致，同时发来两个请求时第二个失败也一样；不能为外租、在修或已报废的设备打开维修，也不能关闭两次；`Retired` 需要区域经理或管理员；状态接口拒绝把设备移入或移出 `UnderRepair`；迁移的补填（在修的设备得到一次未关闭的维修，描述是它最近的原因）；分店列表限于该分店并按上述顺序；报表与通过 API 建出的订单的手工计数一致（有损坏费的维修、收费少于费用的、没有收费的、报废的），按币种也一致；每个新端点都过角色矩阵（管理员、本区域经理、其他区域经理、本分店员工、其他分店员工、未登录）。
- 后台（Vitest）：维修标签页及其对话框、设备页上的打开对话框、不再有维修的状态对话框、看板的数量、报表页。
- 端到端：通过 API 为一台设备开一次维修（验收路径由集成测试覆盖），其产品的空闲数减一；管理员在分店的维修标签页以修好并带费用关闭它，数量回升；维修报表显示这笔费用。

**未决问题。** 把配件和人工作为维修的行、外部维修商，以及只从将来某天起占用设备的维修，都不做；费用只有一个金额。到期要保养的设备在维修时是否顺便保养，留给员工决定。

**退出标准**：设备处于维修，当且仅当它有一次未关闭的维修，由并发打开和关闭维修的测试以及迁移的补填证明；验收为每台损坏的设备只打开一次维修；费用与所收损坏费的对照在测试里与手工计数一致；每个新端点通过角色矩阵；测得的中位数达到目标，否则设计说明原因；端到端路径在 CI 中通过。

## M21 红字发票

**目标**：让开错的发票可以更正。发票（M16）只能插入，在 M21 之前没有任何办法更正：一笔本不该收的损坏费用，或多算了一天的租金，会一直留在账上，为此退的钱也无处记录。红字发票（credit note）收回发票所开金额的全部或一部分，发票本身不变。它只会减少客户应付的钱。

**1. 红字发票。** 一张红字发票属于一张发票。一张发票可以有多张红字发票。

| 表 | 列 |
| --- | --- |
| CreditNotes | Id、InvoiceId、OrderId、Number（唯一）、IssuedAt、IssuedBy、Reason、Lines（JSON）、HireNet、HireTax、ChargesNet、ChargesTax、Total；只能插入 |
| CreditNoteCounters | RegionId、Last：一个区域用过的最后一个红字发票号 |
| OrderEvents | `Type` 的检查约束里加一个新类型 `CreditNoteIssued` |

- 红字发票指明发票上的行，每行是一条租金行或一条附加费用行，并给出一个税前金额：大于 0，且不超过该行的剩余额，即该行税前额减去之前的红字发票已收回的部分。原因必填，1 到 200 个字符。
- `CreditNoteCalculator` 是纯函数。输入是发票的数字、每行已收回的税前额和本次要求的金额；返回红字发票的数字，或指出哪一行要得太多。
- **税**按发票算税的方式计算。发票对租金按小计整体算一次税（M5），对每条附加费用单独算税（M16）。所以一次红冲的税等于“包括本次在内累计红冲额的税”减去“之前累计红冲额的税”，按发票的税率，四舍五入（远离零）到分：租金整体算一次，每条费用行各算一次。无论一张发票分几次红冲，全部红冲后退回的正好是它的税额和总额。
- 号码是 `<RegionCode>-CN-<000000>`，每个区域连续无间隔，在同一事务里从 `CreditNoteCounters` 的该区域行取得，与发票号一样。
- `CreditNotes` 像 `Invoices` 一样只能插入：触发器拒绝一切更新和删除，拦截器拒绝保存这样的修改。数据库检查各数字相加正确。开错的红字发票无法更正，只能开的时候小心。
- 发票所属区域的区域经理和管理员可以开红字发票，因为每一张都在放弃钱款。员工以及所有能看到发票的人都可以查看。

**2. 已关闭订单的余额。** 已关闭的订单是结清的：已付清，或部分核销（M16）。红字发票降低了它本应花费的钱。

- `net = Total − Credited − Deposit − Payments + Refunds`，其中 `Total` 是发票总额，`Credited` 是它的红字发票总额之和。未关闭的订单 `Credited` 为零，什么都不变。
- `net` 为负时，分店欠客户这么多钱，用分店退款（M16）还给客户；已关闭订单只为此接受退款，且不超过这个数。`net` 为正时，它是仍然核销掉的金额：红字发票先冲减从未收到的欠款，只对实际收到过的钱退款。因此订单的核销额是 `max(0, net)`，余额是 `min(0, net)`。
- 按实际构建，结算在余额之外返回 `credited` 和 `writtenOff`，所以已核销的关闭订单报告的余额为零。
- 订单保持 `Closed`。已关闭订单不再收款，也不能加任何东西：少开了钱的发票不做更正。
- 开红字发票和退款都会改变订单版本并写一条事件，像所有结算动作一样，所以两张同时开的红字发票不会拿走同一笔剩余额：第二张发现版本过期。

**3. 其他读取发票的地方。**

- **收入**（M17）把红字发票计在开出它的那个月，而不是原发票的月份，所以过去的月份永不变化：每个币种块加一个税前的 `Credited` 数字，收入是开票额减去红冲额。红冲的税从显示的税额里扣除。某个月可以是负数。红冲的租金归到原发票行记录的类别。
- **应收**（M17）把已核销订单按仍核销的金额列出，归零时移除。新增一块列出分店欠款的已关闭订单，带金额和自红字发票起的账龄。
- **维修**（M20）的已收金额是损坏费用减去从中红冲的部分。

**API**

- `GET /api/orders/{id}/credit-notes`：该发票的红字发票（新的在前），以及每一行还可红冲多少。超出调用者范围或订单没有发票时返回 404。
- `POST /api/orders/{id}/credit-notes`（`reason`，以及由 `kind`、`index`、`amount` 组成的 `lines`），带 `If-Match` 和可选的 `Idempotency-Key`。某行要得太多是该行的字段错误；没有发票的订单返回 409 `INVALID_TRANSITION`。
- `GET /api/orders/{id}/settlement` 显示红冲总额、已关闭订单的余额和仍核销的金额。`POST /api/orders/{id}/payments` 接受余额为负的已关闭订单的退款。
- `GET /api/shop/orders/{number}/credit-notes`：客户自己订单的红字发票。

**邮件**：客户通过发件箱（M12）收到“Your credit note”邮件，带金额、原因、链接，以及是否会退钱。

**后台。** 发票页在发票下方列出红字发票，并给有权限的人提供“开红字发票”：对话框里列出每一行、剩余可冲额、金额和原因。每张红字发票是一个独立页面 `/orders/{id}/credit-notes/{creditNoteId}`，带打印样式。订单的结算部分显示已红冲金额，欠客户钱时提供“退款”。

**店面**：客户的已关闭订单列出它的红字发票，每张有可打印的页面。

**4. 种子、测量和测试。** 种子给每家分店的已关闭订单开两张红字发票：一张已退款，一张退款仍欠着。报表在大种子数据上重新测量，`seed-large` 给约二十分之一的发票开红字发票（目标同 M17：单个分店中位数低于 300 毫秒，所有分店低于 1.5 秒）。

**实测。** 按实际构建，种子给每家分店两张已关闭订单各红冲最多 40.00 的租金，`seed-large` 给每第二十张发票红冲最多 20.00，并给其中十分之九退款。在大种子数据上（10,000 台设备、100,168 条预订、51,001 张发票、2,559 张红字发票、3,091 张欠款或已核销的订单、261 张待退款订单），Release 构建，预热 10 次后计时 10 次，奥克兰分店，截至当天的一个季度，开发机同时还在跑别的工作：收入报表单店中位数 230 毫秒、七家分店 1,272 毫秒；应收 167 毫秒和 1,058 毫秒；维修报表 10 毫秒和 26 毫秒。全部在目标内，没有加索引。待退款列表不分页，因为预计它一直很短。

**测试**

- 单元：`CreditNoteCalculator` 用 FsCheck：任何一行都不会被红冲超过其税前额；以任意次数、任意顺序全部红冲，得到的正好是发票的税额和总额；红字发票的数字相加正确；已关闭订单的余额恒等式。
- 集成：全额和分次红冲；某行要得太多；并发以及开具失败后号码无间隔；两张红字发票争抢同一剩余额；退款及其上限；核销过的发票红冲额低于和高于核销额；数据库拒绝更新和删除；收入、应收、维修报表对照通过 API 开出的红字发票；角色矩阵。
- 后台和店面（Vitest）：对话框、页面、结算部分。
- 端到端：经理红冲一张已关闭订单的费用，退款，结算重新为零，客户在店面看到红字发票并收到邮件。

**未决问题。** 少开了钱的发票需要第二张发票，本次不做：一个订单只有一张发票。撤销红字发票也不做。为红字发票通过支付提供方退还在线押金也不做：退款在分店记录，与 M16 的相同。

**退出标准**：任何发票行都不会被红冲超过其税前额（并发下也是如此）；区域内每个红字发票号只用一次且无间隔；发票永远不变；已关闭订单的退款永远不超过实收；报表与发票和红字发票一致；每个新端点通过角色矩阵；测得的中位数达到目标，或设计说明原因；端到端路径在 CI 中通过。

## M22 之前没做的部分

**目标**：补上 M18 到 M21 和 M12 客户账号里写明“不做”的内容。上线部分仍然暂停。凡是需要外部服务的地方都用假的实现，和开发环境的支付一样。

**1. 补开单和撤销红字发票。** 少开了钱的发票用**补开单（debit note）**更正：第二份单据，给一张发票追加费用行（类型、说明、税前金额，损坏费用可选设备），并写明原因。

- `DebitNotes` 只能插入，按区域从 `DebitNoteCounters` 无间隔编号（`<区域>-DN-000001`），税率沿用发票，每行舍入一次。由该区域的区域经理和管理员开具。
- 补开单的行可以像发票的费用行一样被红冲：在 `CreditNoteCalculator` 里它们是排在发票自身费用行之后的费用行。
- **撤销（reversal）**收回一张红字发票。它是一张指明该红字发票、原样重复其金额和税额的补开单。只有一张发票最新的、尚未撤销的红字发票可以撤销，这样其他红字发票的税额仍然加得起来；一张红字发票最多撤销一次。撤销过的红字发票不再占用行的可红冲额。
- 已关闭订单的余额：`writtenOff = max(0, invoice.writtenOff − credited)`，其中 `credited` 不含撤销过的红字发票；`balance = total + debited − credited − deposit − payments + refunds − writtenOff`。`debited` 只计不是撤销的补开单，撤销的金额不会重复计算。余额为正的已关闭订单接受不超过该数的付款。
- 收入把补开单和撤销计在开出的月份，列为 `Debited`；收入 = 开票额 + 补开 − 红冲。应收把欠款的已关闭订单按最新补开单的日期列出。维修报表把补开单里的损坏费用行算作已收取。
- 客户收到邮件，并能在网店和红字发票一起阅读和打印补开单。

**2. 把在线押金退回去。** 当分店欠客户钱、且该订单的在线押金已付时，区域经理或管理员可以把不超过欠款的金额退回卡里，最多为押金减去已经退回卡里的部分。支付网关支持部分退款，幂等键由订单和订单版本生成，重复请求只退一次；这笔退款记为分店退款，方式为 `Online`，只有这条路径能用它。开发和 CI 用假网关。

**3. 维修。**

- 维修可以列出**配件和工时**：每行有种类、说明、数量和单价。有明细时费用是它们之和；没有明细时仍是一个金额。
- 维修可以写明**外部维修商**及其单号。
- 维修可以**预约**在将来开始，带预计天数。它为这几天占一个维护时段，设备仍保持在用。员工开始它时维修变为未关闭、设备进入 `UnderRepair`；取消则释放时段。一台设备最多有一项未关闭或预约中的维修。预约维修的时段不能单独释放；设备归还时报损会直接开始这项预约维修。

**4. 找设备和提醒。**

- 选了分店和日期的分类页或搜索页可以**只列出可租的**，先过滤再分页：`GET /api/public/availability/search`。
- 有专属价目表的登录客户看到**自己的“起步价”**，由浏览器从 `GET /api/shop/rates` 读取；缓存的页面对所有人仍然一样。
- **报价快过期**是一种新提醒：有效期今天或明天结束的报价，提醒一次。
- **短信**：分店开着提醒时，有电话号码的客户同时收到短信。只有假的发送器：短信存进 `SmsOutbox` 并写日志。

**5. 账号。**

- 客户可以在网店开启**两步验证**，用验证器应用和恢复码，和员工自 M10 起一样。登录请求把验证码或恢复码和密码一起提交，API 不保存“登录到一半”的状态；验证码错误计入锁定次数。员工无法替客户关闭它：验证器和恢复码都丢了的客户将无法登录。
- 每天的任务删除注册满七天后**邮箱仍未确认的客户账号**（有购物车或已关联客户的除外）。审计日志保留关于它们的记录，因此 `AuditEntries` 不再有指向用户表的外键，删除时另记一条不含邮箱的记录。

**6. 种子、测量和测试。** 种子给每家分店一张补开单、一张被撤销的红字发票、一项带明细和维修商的维修、一项预约维修。报表和新的搜索在大种子数据上测量（目标同 M17、M18）。单元测试覆盖计算器和规划器，集成测试覆盖每个端点和角色矩阵，Vitest 覆盖界面，端到端测试覆盖补开单、押金退回卡、预约维修和开了两步验证的客户。

**测量结果。** 大种子数据（10,000 台设备、99,747 条预订）上，Release 构建，10 次预热后计时 10 次，以奥克兰分店、截至当天的一个季度为例，开发机同时在忙别的工作：收入单店中位数 208 ms、全部七家 1,149 ms；应收 208 ms 和 1,359 ms；利用率 262 ms 和 1,495 ms；只列可租设备的公开搜索 28 ms，带关键词 18 ms。全部在目标以内，没有新增索引。同一台机器在更高负载下的前两遍测量里，应收或收入曾超过目标，见 M22 报告。

**未决问题。** 真实短信和真实的卡退款需要外部服务和密钥，不在 M22 内。补开单没有到期日，也不计利息。

**退出标准**：发票永远不变；一张红字发票最多撤销一次；编号无间隔；在线押金退回永远不超过已付金额；设备恰好在有未关闭维修期间处于维修中；每个新端点通过角色矩阵；测得的中位数达到目标，或设计说明原因；端到端路径在 CI 中通过。

## 路线图

| 里程碑 | 主题 | 主要学到的东西 |
| --- | --- | --- |
| M1 | 基础与分店 | 完整的纵向切片、Identity、从 OpenAPI 到类型化客户端、Testcontainers |
| M2 | 设备目录 | 关联关系、服务端搜索和分页、种子数据 |
| M3 | 可用性 | 区间逻辑、加锁、幂等、时区、后台服务 |
| M4 | 客户与价格 | 纯领域逻辑、性质测试、金额 |
| M5 | 订单 | 状态机、事务、ETag、基于资源的授权 |
| M6 | 加固与演示 | 容器、端到端测试、性能、可观测性 |
| M7 | 性能与维护 | 大数据量下的查询计划与统计信息、依赖的自动更新 |
| M8 | 调拨与部分归还 | 第二个状态机、调动两端的授权、按设备计价、分配的属性测试 |
| M9 | 价格扩展 | 争夺最低价的多条规则、增加规则时保持不变式、只属于一个客户的数据 |
| M10 | 用户与实时 | Identity 的安全戳和双因素登录、由数据库保证的只插入日志、用 SignalR 把改动推送到浏览器 |
| M11 | 公开目录 | 用 Next.js 做第二个前端、服务器渲染和按标签缓存、outbox、搜索引擎与无障碍 |
| M12 | 客户账户 | 员工之外的第二种身份、邮箱确认和找回密码、邮件 outbox |
| M13 | 在线预订 | 用 hold 做购物车、跨模块在一个事务里下单、员工与公众之间的并发 |
| M14 | 支付与上线 | 支付服务的测试模式和 webhook、健康检查、`migrate` 和 `reset` 命令以及 Bicep 文件。上线本身（部署与监控）由项目负责人暂停，放在“Going live (deferred)”里程碑里 |
| M15 | 日常维护 | 代码扫描、一个依赖机器环境的时区测试、SMTP 登录设置、把镜像发布到镜像仓库 |
| M16 | 结算 | 账目对得上的钱：纯函数的余额计算、并发下无间隔的发票号、不能修改的表、开出后永不改变的发票 |
| M17 | 报表 | 在大数据量上测量的多行查询、同一个数字在 SQL 和经过测试的代码里算出、不跨币种求和、不会被当作公式运行的 CSV |
| M18 | 找设备 | 一次查询读出整页的价格和档位、搜索排序、用纯函数从数据算出建议、让缓存的页面对每位访客保持相同 |
| M19 | 提醒与保养 | 无论运行多少次都只发一次的后台作业、对到期事项的纯函数规划、由历史算出的计划、通过与维护相同的代码订下时间 |
| M20 | 维修 | 必须跟着记录走的状态、每台设备只能有一项未关闭工作的唯一索引、根据历史补填的迁移、用纯函数算已收回与已花费的钱 |
| M21 | 红字发票 | 用第二条记录更正不可变记录、让分次舍入的税加起来等于整体、欠客户的钱、过去的期间不改变 |
| M22 | 之前没做的部分 | 第二种更正单据、可安全重试的部分退款、预约的工作、先过滤再分页 |

每个里程碑开始时，会变成一个 GitHub milestone，每项任务一个 issue。

每个里程碑结束时，在 `docs/reports/M<n>.md` 写一份交付报告，旁边放中文译本。报告列出做了什么（issue 和 pull request）、如何验证（命令、测试数量、CI 运行）、每条完成标准及其证据、与本设计的偏差，以及发现的问题和遗留事项。同一个 pull request 把本设计更新为实际做出来的样子。之后关闭对应的 GitHub milestone。

## 以后的想法

- 把容器部署到云服务：已列入 M14，项目负责人在 2026-12-10 暂停了它；“Going live (deferred)”里程碑里有它的任务。

## 待定问题

- 许可证：M6 中确定为 MIT，见 `LICENSE`。
- 仓库是否公开：2026-12-06 已确定，仓库已公开。
- 托管方案和费用：重新开始上线时，由项目负责人从 M14 的比较中选定。Azure 的免费账号给 30 天的 200 美元额度，之后要升级到按量付费，而且一直在线的 API 比免费额度能覆盖的更贵，所以选择之前先核对费用。
