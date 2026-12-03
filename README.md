# com.coffeebean.purchase

CoffeeBean 支付模块：基于 Unity IAP 5.4 的内购统一封装。

- **独立模块**：运行时不依赖 CoffeeBean 任何其他模块，单独安装即可独立工作（仅 Excel 配置工具链在编辑器期依赖 `com.coffeebean.excel`，Editor-only）；工程装有 Core 时自动集成（注册进服务注册表，可由 Module Manager 管理装卸）
- **Excel 驱动配置**：编辑器内选择一张 Excel 表配置所有商品，校验后生成 `IapConfig.asset + .json`；打包前自动重新解析，保证配置最新
- **可选服务器二次确认**：无服务器时可正常购买；有服务器时通过 `IPurchaseVerifier` 做收据核销，未确认的购买保持 Pending，崩溃/断网后自动补发不丢单
- **恢复购买**：统一恢复接口，按平台处理

## 安装

```json
{
  "dependencies": {
    "com.coffeebean.purchase": "https://github.com/Herschy0829/com.coffeebean.purchase.git#v0.4.1"
  }
}
```

## 快速开始（运行时）

```csharp
using CoffeeBean.Purchase;

// 1. 初始化（config 由 Excel 生成；verifier 可选）
var service = IapService.Instance;
service.Initialize(config, serverVerifier /* IPurchaseVerifier 可选 */);
service.OnInitialized += () => Debug.Log("商品已下发");
service.OnPurchaseSucceeded += order => GrantItem(order.InternalId); // 发货

// 2. 查询商品（通过内部 ID 或平台 ID）
IapProduct p = service.GetProduct("gem_100");              // 内部 ID
IapProduct g = service.GetProductByGoogleId("com.xxx.gem"); // Google ID
IapProduct a = service.GetProductByAppleId("com.xxx.ios");  // Apple ID
Debug.Log($"价格: {p.LocalizedPriceString} 货币: {p.CurrencyCode}");

// 3. 购买 / 恢复购买
service.Purchase("gem_100");   // 服务器核销开启时自动走 IPurchaseVerifier，Pending 未确认自动补发
service.RestorePurchases();

// 4. （可选）手动确认待处理订单
//    Unity IAP 5 默认会在拉取历史购买时自动确认，多数项目无需调用；
//    若你要自己掌控"何时算已发货/已消耗"，可在发放成功后显式确认：
// service.ConfirmPendingPurchase(order.TransactionId);
```

> 无服务器时 `serverVerifier` 传 null 且关闭 `IapConfig.serverVerifyEnabled`，购买直接完成。
> 服务器核销开启时，未确认的购买保持 Pending，崩溃/断网后下次启动 `FetchPurchases` 自动补发。

## 失败恢复与刷新（0.4.1+）

```csharp
// 商店连接失败 / 运行中掉线：OnInitFailed 会给出原因（"Store disconnected: …"）
service.OnInitFailed += reason => Debug.LogWarning("商店不可用: " + reason);

// 业务按自己的节奏重连（切前台、打开商城、或按 3s/10s/30s 退避）——模块内不藏定时器
service.RetryInitialize();

// 长会话里商店改价 / 补上架：重新拉一次商品（已有拉取在途时自动忽略）
service.RefreshProducts();

// 可选：自定义商品拉取的重试次数（默认 3 次、1s/2s 退避；传 1 = 不重试）
service.SetProductFetchRetryPolicy(3);

// 一次性接线：也可以只在启动失败时兜底
// service.OnInitFailed += _ => service.RetryInitialize();
```

> 商品拉取默认对**可重试**的失败做有界退避（如 Google Play 的 `SERVICE_DISCONNECTED` / `SERVICE_UNAVAILABLE`）；
> 商品未上架、ID 拼错这类**不可重试**失败会立即回调 `OnInitFailed`，不会空转重试。
> iOS 侧商品拉取失败本身不可重试（Unity IAP 传 `isRetryable=false`），靠业务调 `RetryInitialize()` 恢复。

## Excel 列规范

| 列名 | 类型 | 必填 | 说明 |
|------|------|------|------|
| `Id_s` | string | ✅ | 内部商品 ID（服务端对账/补发用），唯一；为空视为注释行，跳过 |
| `GoogleProductId_s` | string | ✅ | Google Play 商品 ID，唯一；无效（空/占位符）则商品不参与初始化 |
| `AppleProductId_s` | string | ✅ | App Store 商品 ID，唯一；无效（空/占位符）则商品不参与初始化 |
| `ConsumeType_i` | int | ✅ | **直映商品类型：0=可消耗**（可重复购买）**1=不可消耗**（礼包/永久解锁）；2（订阅）v1 暂不支持，填 2 报错 |
| `IapType_i` | int | | 显式商店类型（可选，**优先于 ConsumeType_i**）：0=可消耗 1=不可消耗；2（订阅）v1 暂不支持，填 2 报错 |
| `Title_s` | string | | 兜底显示名 |
| `Description_s` | string | | 兜底描述 |
| `Price_f` | float | | 价格锚点（实际价格以商店下发为准；支持 `¥68` 这类字符串取数字部分） |
| `Currency_s` | string | | 货币代码覆盖（3 位大写） |
| `Enabled_i` | int | | 0/1 上架开关，默认 1 |
| `Group_s` | string | | 分组/礼包标识 |
| `SortOrder_i` | int | | 排序 |
| `Verify_i` | int | | -1 跟随全局 / 0 否 / 1 是 |
| `Extra_s` | string | | 扩展透传（JSON） |

> 支持别名与双行表头：字段名行可在前 3 行任意位置（如"中文说明行 + 字段名行"）；列名兼容 `ID_i`/`DefaultPrice_s`/中文表头等。

## 依赖

- `com.unity.purchasing` 5.4.x（Unity IAP）
- MiniExcel 1.46（Editor-only，Excel 解析，`Editor/MiniExcel/`，约 490KB / 4 个 DLL；仅支持 `.xlsx`）

## License

[MIT](LICENSE.md)
