namespace CoffeeBean
{
    /// <summary>订单类型。</summary>
    public enum IapOrderKind
    {
        /// <summary>已确认（可发货）。</summary>
        Confirmed,

        /// <summary>待处理（等待用户操作/商店处理，或等待服务器核销）。</summary>
        Pending,

        /// <summary>失败。</summary>
        Failed,

        /// <summary>延迟（如 App Store 家长同意）。</summary>
        Deferred,
    }

    /// <summary>
    /// 模块内部订单模型（由适配层从 Unity IAP 的 Order 转换而来）。
    /// </summary>
    public sealed class IapOrder
    {
        public IapOrderKind Kind;

        /// <summary>内部商品 ID。</summary>
        public string InternalId;

        /// <summary>交易 ID。</summary>
        public string TransactionId;

        /// <summary>收据（JSON）。</summary>
        public string Receipt;

        /// <summary>
        /// **StoreKit 2 单笔交易的 JWS**（`IOrderInfo.Apple.jwsRepresentation`）。
        ///
        /// 用途：服务端可直接用 App Store Server API 验签这一笔交易，不必从"整包 App Receipt"里筛；
        /// 归因打点也用它当 purchaseToken（单笔凭据，比整包收据更合适）。
        ///
        /// 仅 iOS + StoreKit 2（iOS 15+）有值；Android、StoreKit 1 回退、以及从本地队列重放的历史单
        /// 都可能为空 —— 调用方必须回落到 <see cref="Receipt"/> / <see cref="TransactionId"/>。
        /// </summary>
        public string Jws;

        /// <summary>商店名（如 GooglePlay / AppleAppStore）。</summary>
        public string StoreName;

        /// <summary>失败原因（Kind=Failed 时）。</summary>
        public string FailureReason;

        /// <summary>失败/详情消息。</summary>
        public string Details;

        public override string ToString() => $"[{Kind}] {InternalId} txn={TransactionId} reason={FailureReason}";
    }
}
