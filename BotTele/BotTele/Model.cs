
public class TransactionRecord
{
    public string OrderCode { get; set; } // transId
    public long ChatId { get; set; }
    public int Quantity { get; set; }
    public long TotalAmount { get; set; }
    public bool IsNewType { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string Status { get; set; } = "PAID";
}

public class PurchaseSession { public bool AccNew { get; set; } public string Step { get; set; } }
public class X_Acc { public string ID { get; set; } public string TK { get; set; } public string MK { get; set; } public bool AccNew { get; set; } }
public class SoldAccount
{
    public int Id { get; set; }
    public string TransactionId { get; set; } // Mã đơn từ PayOS
    public long ChatId { get; set; }          // ID người mua
    public string Credentials { get; set; }   // Nội dung TK|MK
    public bool IsNew { get; set; }           // Loại tài khoản
    public DateTime PurchaseDate { get; set; } = DateTime.Now;
}