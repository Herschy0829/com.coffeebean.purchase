using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace CoffeeBean
{
    /// <summary>
    /// 支付模块对外门面：初始化、商品缓存查询、购买（可选服务器二次确认）、恢复购买。
    /// 通过 IIapStoreAdapter 与商店解耦；默认使用 UnityIapStoreAdapter（Unity IAP 5.4）。
    /// </summary>
    public sealed class IapService
    {
        private readonly IIapStoreAdapter _adapter;
        private readonly PurchaseJournal _journal = new PurchaseJournal();
        private readonly Dictionary<string, IapProduct> _byInternal = new Dictionary<string, IapProduct>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _byGoogle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _byApple = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>IapConfig 在 Resources 下的默认路径（与 Editor 生成器保持一致）。</summary>
        private const string DefaultConfigResourcePath = "CoffeeBean/IapConfig";

        private IapConfig _config;
        private IPurchaseVerifier _verifier;
        private bool _initializing;
        private bool _initialized;
        private bool _fetchingProducts;
        private string _purchasingInternalId;

        /// <summary>
        /// 默认实例（使用真实商店适配层）。惰性创建：编辑器/测试环境商店工厂未注册时
        /// 回退到 DisabledStoreAdapter，避免类型初始化抛异常。集成模式可由 Core 注册，独立模式直接使用。
        /// </summary>
        public static IapService Instance
        {
            get
            {
                if (_instance == null)
                {
                    try
                    {
                        _instance = new IapService(new UnityIapStoreAdapter());
                    }
                    catch (Exception e)
                    {
                        IapLog.Warn("Unity store adapter unavailable, using disabled adapter: " + e.Message);
                        _instance = new IapService(new DisabledStoreAdapter());
                    }
                }
                return _instance;
            }
        }

        private static IapService _instance;

        public IapService(IIapStoreAdapter adapter)
        {
            _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
            WireAdapterEvents();
        }

        public bool IsInitialized => _initialized;
        public bool IsPurchasingInProgress => _purchasingInternalId != null;
        public IapConfig Config => _config;

        /// <summary>初始化完成（商品已下发缓存）。</summary>
        public event Action OnInitialized;

        /// <summary>初始化失败（原因）。</summary>
        public event Action<string> OnInitFailed;

        /// <summary>单个商品缓存更新（下发/变化）。</summary>
        public event Action<IapProduct> OnProductUpdated;

        /// <summary>购买确认并已发货（业务层在此发放权益）。</summary>
        public event Action<IapOrder> OnPurchaseSucceeded;

        /// <summary>购买失败（含原因）。</summary>
        public event Action<IapOrder> OnPurchaseFailed;

        /// <summary>购买待处理（等待用户操作/商店处理）。</summary>
        public event Action<IapOrder> OnPurchasePending;

        /// <summary>购买被延迟（如家长同意）。</summary>
        public event Action<IapOrder> OnPurchaseDeferred;

        /// <summary>恢复购买完成（success + message）。</summary>
        public event Action<bool, string> OnRestoreFinished;

        /// <summary>恢复购买失败（原因）。</summary>
        public event Action<string> OnRestoreFailed;

        /// <summary>补发：历史购买重新处理完成（崩溃/断网恢复）。</summary>
        public event Action<IapOrder> OnPendingPurchaseReprocessed;

        // ========== 生命周期 ==========

        /// <summary>
        /// 初始化：连接商店 → 拉取商品 → 拉取历史购买（补发）。
        /// </summary>
        /// <param name="config">Excel 生成的配置；为空时尝试 Resources.Load("CoffeeBean/IapConfig")。</param>
        /// <param name="verifier">服务器二次确认实现（可选；为空或全局关闭时直接完成购买）。</param>
        public void Initialize(IapConfig config, IPurchaseVerifier verifier = null)
        {
            if (_initialized || _initializing) return;

            _config = config ?? Resources.Load<IapConfig>(DefaultConfigResourcePath);
            if (_config == null)
            {
                OnInitFailed?.Invoke("IapConfig not found. Generate it via Window > CoffeeBean > Purchase Config.");
                return;
            }
            _verifier = verifier;
            _initializing = true;
            _fetchingProducts = false;

            try
            {
                _adapter.SetProcessPendingOrdersOnFetch(true); // 补发：拉取历史购买时自动处理待处理订单
                _adapter.Connect();
            }
            catch (Exception e)
            {
                // 连接直接抛异常时也必须复位，否则 _initializing 永久为 true → 以后每次 Initialize 都被挡掉
                _initializing = false;
                OnInitFailed?.Invoke("Store connect failed: " + e.Message);
                return;
            }

            if (_adapter is DisabledStoreAdapter)
            {
                _initializing = false;
                OnInitFailed?.Invoke("Unity IAP store is not available (store factory missing).");
            }
        }

        // ========== 失败恢复 / 商品刷新 ==========

        /// <summary>
        /// **重新初始化**（启动失败或断线后的重试入口，幂等）。
        ///
        /// 何时需要：启动时商店连接失败、或运行中 <see cref="OnInitFailed"/> 报出
        /// "Store disconnected: …" 之后。模块**不会**自己轮询重连 —— 重试节奏交给业务
        /// （例如切前台、打开商城、或按 3s/10s/30s 退避自己调本方法），避免模块内藏定时器。
        /// </summary>
        public void RetryInitialize()
        {
            if (_initialized)
            {
                IapLog.Log("RetryInitialize: already initialized, skipped.");
                return;
            }
            if (_initializing || _fetchingProducts)
            {
                IapLog.Log("RetryInitialize: another attempt is already in progress, skipped.");
                return;
            }

            if (_config == null)
            {
                _config = Resources.Load<IapConfig>(DefaultConfigResourcePath);
                if (_config == null)
                {
                    OnInitFailed?.Invoke("IapConfig not found. Generate it via Window > CoffeeBean > Purchase Config.");
                    return;
                }
            }

            IapLog.Log("RetryInitialize: reconnecting to store...");
            _initializing = false;
            Initialize(_config, _verifier);
        }

        /// <summary>
        /// **刷新商品缓存**（价格 / 可售状态）。
        ///
        /// 用途：长会话里商店改价、补上架、下架 —— Google 明确不建议长期缓存商品详情
        /// （stale 的 ProductDetails 会让拉起收银台直接失败）。
        /// 前提：商店已连接；未连接请先 <see cref="RetryInitialize"/>。
        /// 幂等：已有拉取在途时直接忽略，避免撞上 Unity IAP 的
        /// "FetchProducts cannot be invoked if a fetch is already in progress"。
        /// </summary>
        public void RefreshProducts()
        {
            if (_config == null)
            {
                IapLog.Warn("RefreshProducts: config not loaded, skipped.");
                return;
            }
            if (_initializing)
            {
                IapLog.Log("RefreshProducts: store is still connecting, skipped.");
                return;
            }
            if (_fetchingProducts)
            {
                IapLog.Log("RefreshProducts: a fetch is already in progress, skipped.");
                return;
            }

            _fetchingProducts = true;
            IapLog.Log("Refreshing products...");
            try
            {
                _adapter.FetchProducts(_config.products);
            }
            catch (Exception e)
            {
                _fetchingProducts = false;
                IapLog.Warn("RefreshProducts failed: " + e.Message);
            }
        }

        /// <summary>
        /// 自定义商品拉取的重试策略（仅 <see cref="UnityIapStoreAdapter"/> 生效）。
        /// 默认：最多 3 次、1s/2s 退避；传 <paramref name="maxAttempts"/> = 1 等价于"不重试"。
        /// </summary>
        public void SetProductFetchRetryPolicy(int maxAttempts, int baseDelayMs = 1000, int maxDelayMs = 8000, float factor = 2f)
        {
            if (_adapter is UnityIapStoreAdapter unityAdapter)
            {
                unityAdapter.ProductFetchRetryPolicy = new StoreRetryPolicy(maxAttempts, baseDelayMs, maxDelayMs, factor);
                return;
            }

            IapLog.Warn("SetProductFetchRetryPolicy: current adapter does not support it.");
        }

        // ========== 商品查询 ==========

        /// <summary>按内部 ID 获取商品缓存。</summary>
        public IapProduct GetProduct(string internalId)
            => internalId != null && _byInternal.TryGetValue(internalId, out var p) ? p : null;

        /// <summary>通过 Google 平台 ID 获取商品缓存。</summary>
        public IapProduct GetProductByGoogleId(string googleId)
            => googleId != null && _byGoogle.TryGetValue(googleId, out string id) ? GetProduct(id) : null;

        /// <summary>通过 Apple 平台 ID 获取商品缓存。</summary>
        public IapProduct GetProductByAppleId(string appleId)
            => appleId != null && _byApple.TryGetValue(appleId, out string id) ? GetProduct(id) : null;

        /// <summary>通过当前平台 ID 获取商品缓存（Google 或 Apple 任一匹配）。</summary>
        public IapProduct GetProductByPlatformId(string platformId)
            => GetProductByGoogleId(platformId) ?? GetProductByAppleId(platformId);

        // ========== 购买 ==========

        /// <summary>发起购买（内部 ID）。防重入：一次只允许一笔进行中的购买。</summary>
        public void Purchase(string internalId)
        {
            if (!_initialized)
            {
                OnPurchaseFailed?.Invoke(FailOrder(internalId, "StoreNotInitialized", "Store is not initialized yet."));
                return;
            }
            if (_purchasingInternalId != null)
            {
                OnPurchaseFailed?.Invoke(FailOrder(internalId, "PurchaseInProgress",
                    $"Another purchase ({_purchasingInternalId}) is already in progress."));
                return;
            }
            IapProduct product = GetProduct(internalId);
            if (product == null || !product.Available)
            {
                OnPurchaseFailed?.Invoke(FailOrder(internalId, "ProductUnavailable",
                    product == null ? "Product not in cache." : "Product is not available to purchase."));
                return;
            }

            _purchasingInternalId = internalId;
            IapLog.Log($"Purchase started: {internalId}");
            _adapter.Purchase(internalId);
        }

        /// <summary>恢复购买（Apple 恢复交易 / Google 非消耗品恢复）。</summary>
        public void RestorePurchases()
        {
            if (!_initialized)
            {
                OnRestoreFailed?.Invoke("Store is not initialized yet.");
                return;
            }
            _adapter.RestorePurchases((ok, message) =>
            {
                if (ok) OnRestoreFinished?.Invoke(true, message);
                else OnRestoreFailed?.Invoke(message);
            });
        }

        /// <summary>
        /// 手动确认一笔待处理（Pending）订单 —— 转达给商店适配层。
        ///
        /// 什么时候需要：Unity IAP 5 默认启用 <c>ProcessPendingOrdersOnPurchasesFetched</c>
        /// （本模块 <see cref="Initialize"/> 已打开），待处理订单会在拉取历史购买时**自动确认**，
        /// 因此多数项目不需要调用本方法。若你的项目需要自己掌控"何时算已发货/已消耗"
        /// （例如必须等服务器核销或本地发放成功后才确认），可显式调用它。
        ///
        /// 说明：本方法此前缺失 —— <see cref="IIapStoreAdapter.ConfirmPendingPurchase"/> 在
        /// Runtime 里没有任何调用点，业务也无法触达，等于把适配层已有的能力悬空了。
        /// </summary>
        public void ConfirmPendingPurchase(string transactionId)
        {
            if (string.IsNullOrEmpty(transactionId))
            {
                IapLog.Warn("ConfirmPendingPurchase: transactionId 为空，已忽略。");
                return;
            }
            _adapter.ConfirmPendingPurchase(transactionId);
        }

        // ========== 内部：适配层事件 ==========

        private void WireAdapterEvents()
        {
            _adapter.OnStoreConnected += OnStoreConnectedHandler;
            _adapter.OnStoreDisconnected += OnStoreDisconnectedHandler;
            _adapter.OnProductsFetched += OnProductsFetched;
            _adapter.OnProductsFetchFailed += reason =>
            {
                _fetchingProducts = false;
                _initializing = false;
                OnInitFailed?.Invoke("Fetch products failed: " + reason);
            };
            _adapter.OnPurchaseConfirmed += OnPurchaseConfirmed;
            _adapter.OnPurchasePending += order =>
            {
                // ⚠️ PENDING 是"本次购买尝试的终态"（钱还没到账，商店仍在处理）——
                //    必须释放"购买中"状态，否则后续所有购买都会被
                //    Purchase() 里的 "Another purchase (...) is already in progress" 挡死
                //    （真机复现：一笔 PENDING 之后再也买不了下一个）。
                //    订单真正完成时会作为历史购买再次送达（OnPurchasesFetched → Confirmed 补发）。
                _purchasingInternalId = null;
                OnPurchasePending?.Invoke(order);
            };
            _adapter.OnPurchaseFailed += order =>
            {
                _purchasingInternalId = null;
                OnPurchaseFailed?.Invoke(order);
            };
            _adapter.OnPurchaseDeferred += order =>
            {
                _purchasingInternalId = null;
                OnPurchaseDeferred?.Invoke(order);
            };
            _adapter.OnPurchasesFetched += OnPurchasesFetched;
            _adapter.OnPurchasesFetchFailed += message => IapLog.Warn("Fetch purchases failed: " + message);
        }

        private void OnStoreConnectedHandler()
        {
            if (_config == null) return;
            _initializing = false; // 连接已成功，进入"拉取商品"阶段
            _fetchingProducts = true;
            IapLog.Log("Store connected, fetching products and purchases...");
            try
            {
                _adapter.FetchProducts(_config.products);
            }
            catch (Exception e)
            {
                _fetchingProducts = false;
                OnInitFailed?.Invoke("Fetch products failed: " + e.Message);
                return;
            }
            _adapter.FetchPurchases(); // 拉取历史购买（补发）
        }

        /// <summary>
        /// 商店连接断开（含首次连接失败、运行中掉线）。
        ///
        /// 语义：**本次会话的商店能力失效** —— 已下发的商品缓存不再可信（价格/可售状态可能过期），
        /// 因此置 <see cref="IsInitialized"/> = false，并通过 <see cref="OnInitFailed"/> 报给业务；
        /// 业务按自己的节奏调 <see cref="RetryInitialize"/> 重连（重连成功后会重新拉商品）。
        /// </summary>
        private void OnStoreDisconnectedHandler(string reason)
        {
            _initializing = false;
            _fetchingProducts = false;
            _initialized = false;
            // 掉线时"购买中"必然不会有结果回调了，必须释放，否则恢复后第一笔会被当成重入拒绝
            _purchasingInternalId = null;
            IapLog.Warn("Store disconnected: " + reason);
            OnInitFailed?.Invoke("Store disconnected: " + reason);
        }

        private void OnProductsFetched(IReadOnlyList<IapProduct> products)
        {
            _fetchingProducts = false;
            foreach (IapProduct p in products)
            {
                _byInternal[p.InternalId] = p;
                if (!string.IsNullOrEmpty(p.GoogleProductId)) _byGoogle[p.GoogleProductId] = p.InternalId;
                if (!string.IsNullOrEmpty(p.AppleProductId)) _byApple[p.AppleProductId] = p.InternalId;
                OnProductUpdated?.Invoke(p);
            }
            _initializing = false;
            _initialized = true;
            IapLog.Log($"Products fetched: {products.Count}, service initialized.");
            OnInitialized?.Invoke();
        }

        private void OnPurchaseConfirmed(IapOrder order)
        {
            _purchasingInternalId = null;

            if (_journal.Contains(order.TransactionId))
            {
                IapLog.Log($"Purchase already processed, skipped (txn={order.TransactionId}).");
                return;
            }

            if (ShouldServerVerify(order.InternalId))
            {
                VerifyAndFulfill(order);
            }
            else
            {
                Fulfill(order);
            }
        }

        private void OnPurchasesFetched(IReadOnlyList<IapOrder> orders)
        {
            foreach (IapOrder order in orders)
            {
                switch (order.Kind)
                {
                    case IapOrderKind.Confirmed:
                        // 补发：上次未处理完的历史购买
                        if (_journal.Contains(order.TransactionId)) continue;
                        IapLog.Log($"Reprocessing pending purchase: {order}");
                        if (ShouldServerVerify(order.InternalId)) VerifyAndFulfill(order);
                        else Fulfill(order);
                        OnPendingPurchaseReprocessed?.Invoke(order);
                        break;

                    case IapOrderKind.Pending:
                        OnPurchasePending?.Invoke(order);
                        break;

                    case IapOrderKind.Deferred:
                        OnPurchaseDeferred?.Invoke(order);
                        break;
                }
            }
        }

        // ========== 内部：核销 ==========

        private bool ShouldServerVerify(string internalId)
        {
            if (_config == null || !_config.serverVerifyEnabled) return false;
            IapProductDefinition def = _config.FindByInternalId(internalId);
            return def == null || def.serverVerifyOverride != 0; // -1 跟随全局（开）；0 显式关闭；1 显式开启
        }

        private void Fulfill(IapOrder order)
        {
            _journal.Add(order.TransactionId);
            IapLog.Log($"Fulfilled: {order.InternalId} txn={order.TransactionId}");
            OnPurchaseSucceeded?.Invoke(order);
        }

        private async void VerifyAndFulfill(IapOrder order)
        {
            if (_verifier == null)
            {
                IapLog.Warn($"Server verify enabled but no IPurchaseVerifier set; completing purchase directly: {order.InternalId}");
                Fulfill(order);
                return;
            }

            var payload = new PurchasePayload
            {
                InternalId = order.InternalId,
                PlatformProductId = GetProduct(order.InternalId)?.PlatformId ?? string.Empty,
                TransactionId = order.TransactionId,
                Receipt = order.Receipt,
                StoreName = IapPlatform.IsApple ? "AppleAppStore" : "GooglePlay",
            };

            int retries = Mathf.Max(0, _config.verifyRetryCount);
            for (int attempt = 0; attempt <= retries; attempt++)
            {
                VerificationResult result = VerificationResult.Error;
                bool completed = false;
                try
                {
                    Task<VerificationResult> task = _verifier.VerifyAsync(payload);
                    Task finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(_config.verifyTimeoutSeconds)));
                    completed = finished == task;
                    if (completed) result = task.Result;
                }
                catch (Exception e)
                {
                    IapLog.Warn($"Verifier threw (attempt {attempt + 1}/{retries + 1}): {e.Message}");
                }

                if (completed && result == VerificationResult.Verified)
                {
                    Fulfill(order);
                    return;
                }
                if (completed && result == VerificationResult.Rejected)
                {
                    IapLog.Warn($"Server rejected receipt: {order.TransactionId}. Purchase kept unfulfilled.");
                    // 服务器判定无效：必须明确通知业务（玩家已付款但校验被拒，需要提示 / 风控 / 客服介入）。
                    // 保持未核销：交易未确认，若后续人工判定有效，启动补发流程仍可恢复。
                    OnPurchaseFailed?.Invoke(FailOrder(order, "ServerRejected",
                        $"Server rejected receipt for transaction {order.TransactionId}."));
                    return;
                }
                IapLog.Warn($"Server verify failed/timeout (attempt {attempt + 1}/{retries + 1}), will retry.");
            }

            // 重试耗尽：保持未核销。商店侧交易未确认 → 下次启动 FetchPurchases 时再次补发
            IapLog.Warn($"Server verify exhausted retries, purchase kept pending for later re-process: {order.TransactionId}");
        }

        private static IapOrder FailOrder(string internalId, string reason, string details)
            => new IapOrder
            {
                Kind = IapOrderKind.Failed,
                InternalId = internalId,
                FailureReason = reason,
                Details = details,
            };

        /// <summary>从已确认订单派生失败订单：保留交易号 / 商店 / 收据，便于业务侧定位与客服处理。</summary>
        private static IapOrder FailOrder(IapOrder source, string reason, string details)
            => new IapOrder
            {
                Kind = IapOrderKind.Failed,
                InternalId = source.InternalId,
                TransactionId = source.TransactionId,
                StoreName = source.StoreName,
                Receipt = source.Receipt,
                FailureReason = reason,
                Details = details,
            };
    }
}
