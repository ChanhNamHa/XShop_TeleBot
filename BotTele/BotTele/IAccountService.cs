public interface IAccountService
{
    // Lấy số lượng tồn kho (Dùng cache để tránh truy vấn DB liên tục)
    Task<int> GetAvailableCountAsync(bool isNew);

    // Xử lý giao hàng trong một Transaction
    Task<List<X_Acc>> ProcessDeliveryAsync(long chatId, string orderCode, int qty, bool isNew);
}