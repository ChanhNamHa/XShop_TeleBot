using Dapper;
using Microsoft.Data.SqlClient;

public class AccountService : IAccountService
{
    private readonly string _connectionString;

    public AccountService(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<int> GetAvailableCountAsync(bool isNew)
    {
        using var db = new SqlConnection(_connectionString);
        return await db.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM X_Acc WHERE AccNew=@isNew AND IsSold=0",
            new { isNew });
    }

    public async Task<List<X_Acc>> ProcessDeliveryAsync(long chatId, string orderCode, int qty, bool isNew)
    {
        using var db = new SqlConnection(_connectionString);
        await db.OpenAsync();
        using var trans = db.BeginTransaction();

        try
        {
            // 1. Khóa các dòng dữ liệu để tránh Race Condition (Concurrency)
            var accs = (await db.QueryAsync<X_Acc>(
                @"SELECT TOP (@qty) * FROM X_Acc WITH (UPDLOCK, ROWLOCK) 
                  WHERE AccNew=@isNew AND IsSold=0",
                new { qty, isNew }, transaction: trans)).ToList();

            if (accs.Count < qty) throw new Exception("Out of stock");

            // 2. Cập nhật trạng thái kho
            await db.ExecuteAsync(
                "UPDATE X_Acc SET IsSold=1 WHERE ID IN @Ids",
                new { Ids = accs.Select(a => a.ID) }, transaction: trans);

            // 3. Lưu thông tin Transaction tổng quan
            await db.ExecuteAsync(
                @"INSERT INTO Transactions (OrderCode, ChatId, Quantity, Status, CreatedAt) 
                  VALUES (@orderCode, @chatId, @qty, 'PAID', GETDATE())",
                new { orderCode, chatId, qty }, transaction: trans);

            // 4. Lưu chi tiết từng tài khoản đã bán
            var soldDetails = accs.Select(a => new {
                TransactionId = orderCode,
                ChatId = chatId,
                Credentials = $"{a.TK}|{a.MK}",
                IsNew = isNew
            });
            await db.ExecuteAsync(
                @"INSERT INTO SoldAccounts (TransactionId, ChatId, Credentials, IsNew, PurchaseDate) 
                  VALUES (@TransactionId, @ChatId, @Credentials, @IsNew, GETDATE())",
                soldDetails, transaction: trans);

            trans.Commit();
            return accs;
        }
        catch
        {
            trans.Rollback();
            throw;
        }
    }
}