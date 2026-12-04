# Changelog

## [0.4.2] - 2026-12-04

### Added
- **`IapOrder.Jws`** —— 透出 StoreKit 2 的单笔交易 JWS（`IOrderInfo.Apple.jwsRepresentation`）。
  此前只透出"统一收据"里的整包 App Receipt（`Receipt.Payload`），服务端与归因打点都拿不到**单笔**凭据。

  用途：
  - 23002 核销可直接把 JWS 交给 App Store Server API 验签，不必从整包收据里筛交易；
  - 归因打点（HWSDK/Adjust `PurchaseEvent`）的 purchaseToken 可改用它 —— 单笔凭据比整包收据更合适。

  ⚠️ 仅 iOS + StoreKit 2（iOS 15+）有值；Android、StoreKit 1 回退、以及从本地队列重放的历史单可能为空，
  调用方必须回落到 `Receipt` / `TransactionId`。

## [0.4.1] - 2026-12-03

### Added
- **`IapService.RetryInitialize()`** — 初始化失败 / 掉线后的重试入口（幂等）。模块不再"一次失败、整局不可用"。
- **`IapService.RefreshProducts()`** — 重新拉取商品与价格（长会话改价 / 补上架 / 下架）。已有拉取在途时自动忽略，
  不会撞上 Unity IAP 的 "FetchProducts cannot be invoked if a fetch is already in progress"。
- **`IapService.SetProductFetchRetryPolicy(...)`** 与 **`StoreRetryPolicy`** — 有界指数退避（默认 3 次、1s/2s），
  让"最终失败"可见并交给业务按自己的节奏重试；传 1 次等价于不重试。

### Fixed
- **`OnStoreDisconnected` 不再被吞掉**：适配层把控制器的断线事件转发给 `IapService`，后者置 `IsInitialized=false`
  并触发 `OnInitFailed("Store disconnected: …")`。此前这里只打一行日志，连接失败时 `_initializing` 永久卡 `true`，
  外部只能看到无穷无尽的"商店未就绪"。
- **`Initialize()` 连接抛异常时复位 `_initializing`**，避免之后 `Initialize` / `RetryInitialize` 全被守卫挡掉。
- **商品拉取不再固定 `NoRetriesPolicy`**：`UnityIapStoreAdapter.FetchProducts` 改用可配置的
  `ProductFetchRetryPolicy`（默认 `StoreRetryPolicy`）。对商店标记为**可重试**的失败
  （如 Google Play 的 `SERVICE_DISCONNECTED` / `SERVICE_UNAVAILABLE`）最多尝试 3 次、1s/2s 退避；
  商品未上架等**不可重试**的失败立即回调（Unity IAP 只在失败描述 `IsRetryable=true` 时才走重试）。
  修掉"启动时没拉到商品就再也不拉"的行为；iOS 侧商品拉取失败本身不可重试，由业务调 `RetryInitialize()` 恢复。

### Tests
- 新增三条：掉线 → `OnInitFailed` → `RetryInitialize` 恢复；拉取失败 → `OnInitFailed` → 重试恢复；
  `RefreshProducts` 重新拉取。

## [0.4.0] - 2026-09-14

### Added
- **`IapService.ConfirmPendingPurchase(string transactionId)`** —— 手动确认待处理（Pending）订单。
  此前 `IIapStoreAdapter.ConfirmPendingPurchase` 在四个适配器（Unity IAP / Disabled / Demo / Fake）里
  都实现了，但 **Runtime 中没有任何调用点，业务也无从触达** —— 等于把适配层已有的能力悬空了
  （不是"设计上不需要"，是"忘了接出来"）。

  多数项目**不需要**调用它：Unity IAP 5 默认启用 `ProcessPendingOrdersOnPurchasesFetched`，
  本模块 `Initialize` 也已打开该开关，待处理订单会在拉取历史购买时自动确认。
  但需要自行掌控"何时算已发货 / 已消耗"（例如必须等服务器核销或本地发放成功后才确认）的项目，
  现在可以显式调用。

## [0.3.0] - 2026-09-14

### Changed (BREAKING)
- **`ConsumeType_i` 恢复为直映 `IapConsumeType`**：`0=可消耗`、`1=不可消耗`，与 `docs/design-iap.md` §3 的既定契约一致。
  此前实现按"项目约定"做 1 基映射（`1=可消耗`、`2=不可消耗`），与设计文档恰好相反；而 README、实现、测试三者
  一致地实现了这个错误映射，因此偏差长期未被发现（CHANGELOG 0.1.x 条目显示该映射历史上还翻转过一次）。
  **升级注意**：按旧 README 填 `1`（"可消耗"）的表，升级后会被解析为**不可消耗**；填 `2`（"不可消耗"）会变成错误。
  请把配置表改为 `0/1` 直映，或改用 `IapType_i` 显式列。
- **订阅在 v1 一律校验拦截**：`ConsumeType_i=2` 与 `IapType_i=2` 均报错"订阅暂不支持（v1）"。此前 `IapType_i=2`
  可绕过该限制直接产生 `Subscription` 商品，与 `IapConsumeType` 枚举文档及 design-iap.md §11 已确认决策不符。

### Fixed
- `IapConsumeType` 枚举注释不再声称与 `ConsumeType_i` "对应"（该表述掩盖了映射差异），改为明确写出 `0/1` 直映与订阅拦截。
- `Runtime/Bridge/Bridge.cs` 声明的模块版本由 `0.2.0` 修正为与 `package.json` 一致（此前落后一个版本，
  Core 的版本校验与 Hub 显示都会读到错误的 0.2.0）。

### Tests
- `ExcelPipelineTests`：示例表改为 2 行合法（`0` 可消耗 / `1` 不可消耗）+ 订阅（`2`）报错用例；
  显式类型表改为 `IapType` 覆盖 `0/1` 两个方向，并新增 `2` 被拦截的断言。
- `ExcelTestFactory`：示例表与显式类型表的数据/注释同步新映射。

## [0.2.1] - 2026-08-28

### Changed
- **工具入口收敛到 CoffeeBean Hub**：内购配置窗口加 CoffeeBeanToolAttribute 标记（模块内复制同名定义，无需依赖 core），由 Window > CoffeeBean 统一发现打开；移除独立菜单项

# Changelog

## [0.2.0] - 2025-xx-xx

### Changed
- **统一命名空间**：全部类型迁移到 `CoffeeBean` 根命名空间（业务只需 `using CoffeeBean;` 即可使用所有模块主类型），模块内部辅助 / 测试 / 示例保留 `CoffeeBean.X` 子命名空间（父命名空间自动可见）
- **破坏性变更**：旧 `using CoffeeBean.X;` 需移除（类型已上移到根命名空间）

# Changelog

## [0.1.6] - 2025-xx-xx

### Changed
- **Excel 解析迁移到 excel 模块**：`ExcelImporter` 读取层（MiniExcel / 表头检测 / 列名别名归一 / 空行与 # 注释行跳过 / 问题分级）
  重构为基于 `com.coffeebean.excel` 的 `CExcelReader`；本模块只保留 IAP 特有校验
  （ConsumeType/IapType 映射、价格宽松解析、商店 ID 校验、货币/JSON 校验、重复检测）
- 新增依赖 `com.coffeebean.excel`（0.1.0）
- 行为不变：表头检测、列别名、警告分级、必填列校验与 v0.1.5 一致

## [0.1.5] - 2025-xx-xx

### Fixed
- **服务器拒绝核销不再静默**：`VerificationResult.Rejected` 时触发 `OnPurchaseFailed`
  （`FailureReason = "ServerRejected"`），业务方可提示玩家 / 走客服流程；
  订单保持未核销（交易未确认，人工判定有效后启动补发仍可恢复）
- 失败订单携带源订单的交易号 / 商店 / 收据（`FailOrder` 重载），便于定位与客服处理

### Changed
- 拒绝场景日志补充说明

## [0.1.4] - 2025-xx-xx

### Added
- **示例：Purchase Demo**（`Samples~/PurchaseDemo`，Package Manager 可一键导入）：
  完整购买流程演示——初始化、商品下发缓存、查询、购买（可选服务器核销）、发货、失败处理、恢复购买；
  内置假商店适配器（`DemoStoreAdapter`）让全流程在编辑器即可跑通，附 `DemoPurchaseVerifier` 服务器核销示例实现

## [0.1.3] - 2025-xx-xx

### Fixed
- **ConsumeType_i 映射修正**：按项目约定 **1 = 可消耗**（可重复购买）、**2 = 不可消耗**（礼包/永久增益）
  （v0.1.2 曾误映射 1 → 非消耗型；`IapType_i` 显式覆盖不受影响）

## [0.1.2] - 2025-xx-xx

### Changed
- Excel 解析大幅增强（适配真实项目表）：
  - **表头自动检测**：前 3 行中匹配规范列名最多的行作为表头（支持"中文说明行 + 字段名行"双行表头）
  - **列名别名**：兼容 `ID_i` / `DefaultPrice_s` / 中文表头（商品ID、Google商品ID 等）
  - **商店 ID 无效即跳过**：Google/Apple ID 为空或占位符（`-`/`0`/`待定` 等）时，该商品不参与初始化，警告级跳过
  - **类型映射**：`ConsumeType_i` 0=消耗 / 1=非消耗 / 2=映射非消耗（礼包特权类）；新增可选列 `IapType_i` 显式指定商店类型（0/1/2，优先）
  - **警告不阻塞**：注释行、空 ID 行、无效商店 ID 等为警告级，不中断生成；仅真正错误（非法类型、重复 ID、缺必填列）阻塞
  - 价格支持 `¥68` 这类字符串取数字部分

## [0.1.1] - 2025-xx-xx

### Changed
- Excel 解析从 NPOI（13 个 DLL / 17MB）换成 **MiniExcel 1.46**（4 个 DLL / ~490KB，Editor-only）
- 注意：MiniExcel 仅支持 `.xlsx`，不支持旧版 `.xls`（如需要可切 ExcelDataReader）

## [0.1.0] - 2025-xx-xx

### Added
- 配置管线：Excel 解析（NPOI）+ 校验弹窗 + 生成 `IapConfig.asset/.json`
- 编辑器窗口 `Window > CoffeeBean > Purchase Config`
- 打包监听 `IPreprocessBuildWithReport`（打包前强制重解析，失败中止）
- 运行时核心（Unity IAP 5.4）：
  - `IapService` 门面：初始化 / 商品缓存查询（内部 ID / Google ID / Apple ID / 平台 ID）
  - `UnityIapStoreAdapter`：Unity IAP v5 隔离层（唯一接触 UnityEngine.Purchasing 的文件）
  - 购买流程：防重入状态机、可选服务器二次确认（`IPurchaseVerifier`，超时+重试）、Pending 补发、交易去重日志
  - 恢复购买 `RestorePurchases`；历史购买拉取补发（崩溃/断网恢复）
  - `DisabledStoreAdapter` 兜底（编辑器/测试环境不炸）
- Core 可选集成：`CoffeeBean.Purchase.Bridge` 程序集（defineConstraints `COFFEEBEAN_CORE`），
  安装 Core 时自动注册 `IapService` 进服务注册表；无 Core 时完全独立运行
- EditMode 测试：Excel 管线 5 个 + 运行时全流程 11 个

### Notes
- v1 暂不支持订阅（ConsumeType=2 校验拦截）
- v5 中收据/交易 ID 以 Order（IOrderInfo）为准，不从 Product 缓存取
