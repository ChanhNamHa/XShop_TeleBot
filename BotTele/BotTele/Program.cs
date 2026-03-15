using Dapper;
using DotNetEnv;
using Microsoft.Data.SqlClient;
// Sử dụng các namespace mới theo tài liệu
using PayOS;
using PayOS.Models;
using PayOS.Models.V2.PaymentRequests;
using System.Text;
using System.Transactions;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

Env.Load();

// 1. Khởi tạo đối tượng PayOSClient theo tài liệu mới
var payOS = new PayOSClient(
    Environment.GetEnvironmentVariable("PAYOS_CLIENT_ID"),
    Environment.GetEnvironmentVariable("PAYOS_API_KEY"),
    Environment.GetEnvironmentVariable("PAYOS_CHECKSUM_KEY")
);

var botClient = new TelegramBotClient(Environment.GetEnvironmentVariable("BOT_TOKEN"));
string dbConn = Environment.GetEnvironmentVariable("DB_CONN");
var userState = new Dictionary<long, PurchaseSession>();

using var cts = new CancellationTokenSource();

Console.WriteLine("🚀 Bot X-Store đang chạy với PayOS SDK mới...");

botClient.StartReceiving(HandleUpdateAsync, HandleErrorAsync, new ReceiverOptions { AllowedUpdates = Array.Empty<UpdateType>() }, cts.Token);

Console.ReadLine();

async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
{
    if (update.Message is { Text: { } messageText })
    {
        long chatId = update.Message.Chat.Id;
        if (messageText.StartsWith("/")) { userState.Remove(chatId); }
        else if (userState.ContainsKey(chatId) && userState[chatId].Step == "WaitingForQty")
        {
            if (int.TryParse(messageText, out int qty) && qty > 0)
            {
                await ProcessQuantityInput(bot, update.Message, userState[chatId]);
            }
            else
            {
                await bot.SendMessage(chatId, "❌ Vui lòng nhập số lượng hợp lệ.", cancellationToken: ct);
            }
            return;
        }

        switch (messageText.Split(' ')[0].ToLower())
        {
            case "/start":
                await bot.SendMessage(chatId, "👋 Xin chào đến với shop acc X!!! \n\n 📋 Các lệnh nhanh:\n 🛒 /buy Mua hàng.\n ⏱ /history Xem Lịch sử đơn Hàng\n\n 📊 **BÁO GIÁ TÀI KHOẢN X**\n🆕 **X New**: \n<150(999đ / 1) \n>= 150(819đ / 1) ₫\n📅 **X 7 Days**: \n< 150(1.199đ / 1)\n>= 150(819đ / 1)", cancellationToken: ct);
                break;
            case "/buy":
                var keyboard = new InlineKeyboardMarkup(new[] {
                    new [] { InlineKeyboardButton.WithCallbackData("X New", "buy_1"), InlineKeyboardButton.WithCallbackData("X 7 Days", "buy_0") }
                });
                await bot.SendMessage(chatId, "Chọn loại tài khoản:", replyMarkup: keyboard, cancellationToken: ct);
                break;
            case "/history":
                using (var db = new SqlConnection(dbConn))
                {
                    var history = await db.QueryAsync<SoldAccount>(
                        "SELECT TOP 5 * FROM Transactions WHERE ChatId = @chatId ORDER BY CreatedAt DESC",
                        new { chatId });

                    if (!history.Any())
                    {
                        await bot.SendMessage(chatId, "Bạn chưa có giao dịch nào.");
                    }
                    else
                    {
                        string msg = "📜 **5 Giao dịch gần nhất:**\n";
                        foreach (var h in history)
                            msg += $"📍 Đơn `{h.TransactionId}` - {h.PurchaseDate:dd/MM/yyyy HH:mm}\n";
                        await bot.SendMessage(chatId, msg, parseMode: ParseMode.Markdown);
                    }
                }
                break;
        }
    }

    if (update.CallbackQuery is { Data: { } data })
    {
        long chatId = update.CallbackQuery.From.Id;
        var checkAccNew = data == "buy_1";
        userState[chatId] = new PurchaseSession { AccNew = checkAccNew, Step = "WaitingForQty" };
        string messageToUser = "";
        IEnumerable<X_Acc> accs;
        using (var db = new SqlConnection(dbConn))
        {
            accs= (await db.QueryAsync<X_Acc>(
                "SELECT * FROM X_Acc WHERE IsSold = 0"
            ));
        }
        messageToUser = checkAccNew ? $"✨Số lượng acc X New còn: {accs.Count(a => a.AccNew == false)}\nNhập số lượng cần mua: " : $"🕰️Số lượng acc 7 ngày còn: {accs.Count(a => a.AccNew == true)} \nNhập số lượng cần mua: ";
        await bot.SendMessage(chatId, messageToUser, cancellationToken: ct);
    }
}

async Task ProcessQuantityInput(ITelegramBotClient bot, Message msg, PurchaseSession session)
{
    int qty = int.Parse(msg.Text);
    long amount = CalculatePrice(qty, session.AccNew);
    long orderCode = long.Parse(DateTime.Now.ToString("MMddHHmmss"));

    await bot.SendMessage(msg.Chat.Id, "⏳ Đang tạo link thanh toán...");

    try
    {
        // 2. Sử dụng CreatePaymentLinkRequest theo tài liệu mới
        var paymentRequest = new CreatePaymentLinkRequest
        {
            OrderCode = orderCode,
            Amount = amount,
            Description = $"{qty}X",
            // Bạn có thể để link web của bạn hoặc link telegram bot
            CancelUrl = "https://t.me/ShopDanhBanX_bot",
            ReturnUrl = "https://t.me/ShopDanhBanX_bot"
        };

        // Sử dụng phương thức CreateAsync từ tài liệu
        var paymentLink = await payOS.PaymentRequests.CreateAsync(paymentRequest);

        await bot.SendMessage(msg.Chat.Id,
            $"✅ **Đơn hàng: {orderCode}**\n💰 Tiền: {amount:N0} ₫\n\nBấm nút để thanh toán:",
            replyMarkup: new InlineKeyboardMarkup(InlineKeyboardButton.WithUrl("💳 Thanh Toán", paymentLink.CheckoutUrl)),
            parseMode: ParseMode.Markdown);

        // Luồng Check đơn hàng (Polling)
        //_ = Task.Run(async () => {
        //    int checks = 0;
        //    while (checks < 60)
        //    {
        //        await Task.Delay(10000);
        //        try
        //        {
        //            // Sử dụng GetAsync để lấy thông tin đơn hàng
        //            var info = await payOS.PaymentRequests.GetAsync(orderCode);
        //            Console.WriteLine($"Check đơn {orderCode}: Status={info.Status.ToString()}");
        //            if (info.Status.ToString() == "Paid") { 
        //                Console.WriteLine($"Check đơn Thành Công");
        //                    await DeliverProduct(bot, msg.Chat.Id, orderCode.ToString(), qty, session.AccNew);
        //                break;
        //            }
        //        }
        //        catch { }
        //        checks++;
        //    }
        //});
        // Luồng Check đơn hàng (Polling)
        _ = Task.Run(async () => {
            int checks = 0;
            bool isCompleted = false; // Biến để dừng vòng lặp khi có kết quả cuối cùng

            while (checks < 10 && !isCompleted)
            {
                await Task.Delay(60000); // Check mỗi 1p
                try
                {
                    var info = await payOS.PaymentRequests.GetAsync(orderCode);
                    string status = info.Status.ToString();

                    Console.WriteLine($"Check đơn {orderCode}: Status={status}");

                    // 1. Trường hợp thanh toán thành công
                    if (status == "Paid")
                    {
                        Console.WriteLine($"Check đơn {orderCode} Thành Công");
                        await DeliverProduct(bot, msg.Chat.Id, orderCode.ToString(), qty, session.AccNew);
                        isCompleted = true;
                    }
                    // 2. Trường hợp QUÁ THỜI GIAN (Expired)
                    else if (status == "Expired")
                    {
                        await bot.SendMessage(msg.Chat.Id, $"⏰ **Quá thời gian giao dịch!**\nĐơn hàng `{orderCode}` của bạn đã hết hạn thanh toán và bị hủy tự động.", parseMode: ParseMode.Markdown);
                        isCompleted = true;
                    }
                    // 3. Trường hợp KHÁCH HỦY (Cancelled)
                    else if (status == "Cancelled")
                    {
                        await bot.SendMessage(msg.Chat.Id, $"❌ **Giao dịch đã bị hủy!**\nHệ thống đã ghi nhận yêu cầu hủy đơn hàng `{orderCode}` của bạn.", parseMode: ParseMode.Markdown);
                        isCompleted = true;
                    }
                }
                catch (Exception ex)
                {
                    // Chỉ log lỗi, không dừng polling để tránh mất đơn nếu mạng chập chờn
                    Console.WriteLine($"Lỗi polling đơn {orderCode}: {ex.Message}");
                }
                checks++;
            }

            // Nếu sau 60 lần check (10 phút) mà vẫn chưa Paid/Cancelled/Expired
            if (!isCompleted)
            {
                await bot.SendMessage(msg.Chat.Id, $"⚠️ **Thông báo:** Đơn hàng `{orderCode}` đã dừng kiểm tra tự động. Nếu bạn đã thanh toán sau thời gian này, vui lòng liên hệ Admin.");
            }
        });
    }
    catch (Exception ex)
    {
        await bot.SendMessage(msg.Chat.Id, "❌ Lỗi: " + ex.Message);
    }
    userState.Remove(msg.Chat.Id);
}

async Task DeliverProduct(ITelegramBotClient bot, long chatId, string transId, int qty, bool isNew)
{
    using var db = new SqlConnection(dbConn);
    await db.OpenAsync();
    using var transaction = db.BeginTransaction(); // Bắt đầu Transaction để an toàn dữ liệu

    try
    {
        // 1. Lấy danh sách acc từ kho
        var accs = (await db.QueryAsync<X_Acc>(
            "SELECT TOP (@qty) * FROM X_Acc WHERE AccNew=@isNew AND IsSold=0",
            new { qty, isNew },
            transaction: transaction
        )).ToList();

        if (accs.Count < qty)
        {
            await bot.SendMessage(chatId, "😔 Kho hàng không đủ. Liên hệ Admin đơn: " + transId);
            return;
        }

        long totalAmount = CalculatePrice(qty, isNew);
        StringBuilder sb = new StringBuilder();
        var soldList = new List<SoldAccount>();

        foreach (var acc in accs)
        {
            string credentials = $"{acc.TK}|{acc.MK}";
            sb.AppendLine(credentials);
            soldList.Add(new SoldAccount
            {
                TransactionId = transId,
                ChatId = chatId,
                Credentials = credentials,
                IsNew = isNew
            });
        }

        // 2. LƯU THÔNG TIN TRANSACTION (TỔNG QUAN)
        string sqlOrder = @"INSERT INTO Transactions (OrderCode, ChatId, Quantity, TotalAmount, IsNewType, Status, CreatedAt) 
                            VALUES (@OrderCode, @ChatId, @Quantity, @TotalAmount, @IsNewType, 'PAID', GETDATE())";
        await db.ExecuteAsync(sqlOrder, new
        {
            OrderCode = transId,
            ChatId = chatId,
            Quantity = qty,
            TotalAmount = totalAmount,
            IsNewType = isNew
        }, transaction: transaction);

        // 3. CẬP NHẬT KHO & LƯU CHI TIẾT TÀI KHOẢN (SOLDACCOUNTS)
        await db.ExecuteAsync("UPDATE X_Acc SET IsSold=1 WHERE ID IN @Ids", new { Ids = accs.Select(a => a.ID) }, transaction: transaction);

        string sqlInsertSold = @"INSERT INTO SoldAccounts (TransactionId, ChatId, Credentials, IsNew, PurchaseDate) 
                                 VALUES (@TransactionId, @ChatId, @Credentials, @IsNew, GETDATE())";
        await db.ExecuteAsync(sqlInsertSold, soldList, transaction: transaction);

        // XÁC NHẬN HOÀN TẤT GIAO DỊCH DATABASE
        transaction.Commit();

        // 4. Tạo file và gửi cho khách
        string fileName = $"Acc_{transId}.txt";
        await System.IO.File.WriteAllTextAsync(fileName, sb.ToString());

        try
        {
            using (var stream = System.IO.File.OpenRead(fileName))
            {
                await bot.SendDocument(
                    chatId: chatId,
                    document: InputFile.FromStream(stream, fileName),
                    caption: $"✅ **Giao hàng thành công!**\n📦 Đơn hàng: `{transId}`\nSố lượng: {qty} tài khoản."
                );
            }
        }
        finally
        {
            if (System.IO.File.Exists(fileName)) System.IO.File.Delete(fileName);
        }
    }
    catch (Exception ex)
    {
        transaction.Rollback(); // Nếu có lỗi, hoàn trả lại dữ liệu (không trừ kho, không lưu đơn)
        Console.WriteLine($"Lỗi giao hàng đơn {transId}: " + ex.Message);
        await bot.SendMessage(chatId, "❌ Có lỗi xảy ra trong quá trình xử lý đơn hàng. Vui lòng báo Admin!");
    }
}

long CalculatePrice(int qty, bool isNew) => isNew ? (qty < 150 ? qty * 999 : qty * 819) : (qty < 150 ? qty * 1199 : qty * 899);

Task HandleErrorAsync(ITelegramBotClient bot, Exception ex, CancellationToken ct) { Console.WriteLine(ex); return Task.CompletedTask; }
