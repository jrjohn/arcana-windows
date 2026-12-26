using Arcana.Domain.Entities;

namespace Arcana.Data.Local.Impl;

/// <summary>
/// Sample data for a new, empty database.
/// </summary>
public class SampleDataSeederImpl : SampleDataSeeder
{
    private readonly AppDbContext _context;

    public SampleDataSeederImpl(AppDbContext context)
    {
        _context = context;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        // Create sample customers
        var customers = new List<Customer>
        {
            new() { Code = "C001", Name = "Taipei Tech Co., Ltd.", ContactName = "David Wang", Phone = "02-2345-6789", Email = "wang@taipei-tech.com", Address = "100 Xinyi Road, Xinyi District", City = "Taipei", TaxId = "12345678", CreditLimit = 100000, IsActive = true },
            new() { Code = "C002", Name = "Hsinchu Electronics Inc.", ContactName = "Sarah Lee", Phone = "03-5678-1234", Email = "lee@hsinchu-elec.com", Address = "200 Guangfu Road, East District", City = "Hsinchu", TaxId = "23456789", CreditLimit = 200000, IsActive = true },
            new() { Code = "C003", Name = "Taichung Precision Industries", ContactName = "Michelle Zhang", Phone = "04-2345-6789", Email = "zhang@taichung-precision.com", Address = "300 Industrial Road, Xitun District", City = "Taichung", TaxId = "34567890", CreditLimit = 150000, IsActive = true },
            new() { Code = "C004", Name = "Kaohsiung Trading Co.", ContactName = "Michael Chen", Phone = "07-7654-3210", Email = "chen@kaohsiung-trade.com", Address = "400 Zhongshan Road, Qianzhen District", City = "Kaohsiung", TaxId = "45678901", CreditLimit = 80000, IsActive = true },
            new() { Code = "C005", Name = "Taoyuan Logistics Center", ContactName = "Jennifer Lin", Phone = "03-3456-7890", Email = "lin@taoyuan-logistics.com", Address = "500 Zhongzheng Road, Zhongli District", City = "Taoyuan", TaxId = "56789012", CreditLimit = 120000, IsActive = true },
        };
        _context.Customers.AddRange(customers);
        await _context.SaveChangesAsync(cancellationToken);

        // Create sample product categories
        var categories = new List<ProductCategory>
        {
            new() { Code = "ELEC", Name = "Electronics", SortOrder = 1 },
            new() { Code = "COMP", Name = "Computer Peripherals", SortOrder = 2 },
            new() { Code = "OFFICE", Name = "Office Supplies", SortOrder = 3 },
        };
        _context.ProductCategories.AddRange(categories);
        await _context.SaveChangesAsync(cancellationToken);

        // Create sample products
        var products = new List<Product>
        {
            new() { Code = "P001", Name = "Laptop 15-inch", CategoryId = categories[0].Id, Unit = "pc", Price = 35000, Cost = 28000, StockQuantity = 50, MinStockLevel = 10, IsActive = true },
            new() { Code = "P002", Name = "Wireless Mouse", CategoryId = categories[1].Id, Unit = "pc", Price = 800, Cost = 400, StockQuantity = 200, MinStockLevel = 50, IsActive = true },
            new() { Code = "P003", Name = "Mechanical Keyboard", CategoryId = categories[1].Id, Unit = "pc", Price = 2500, Cost = 1500, StockQuantity = 100, MinStockLevel = 20, IsActive = true },
            new() { Code = "P004", Name = "27-inch Monitor", CategoryId = categories[0].Id, Unit = "pc", Price = 12000, Cost = 8000, StockQuantity = 30, MinStockLevel = 5, IsActive = true },
            new() { Code = "P005", Name = "USB Flash Drive 64GB", CategoryId = categories[1].Id, Unit = "pc", Price = 350, Cost = 150, StockQuantity = 500, MinStockLevel = 100, IsActive = true },
            new() { Code = "P006", Name = "Printer", CategoryId = categories[2].Id, Unit = "pc", Price = 8000, Cost = 5000, StockQuantity = 25, MinStockLevel = 5, IsActive = true },
            new() { Code = "P007", Name = "A4 Copy Paper (500 sheets)", CategoryId = categories[2].Id, Unit = "pack", Price = 120, Cost = 80, StockQuantity = 1000, MinStockLevel = 200, IsActive = true },
            new() { Code = "P008", Name = "Webcam", CategoryId = categories[1].Id, Unit = "pc", Price = 1500, Cost = 800, StockQuantity = 80, MinStockLevel = 15, IsActive = true },
        };
        _context.Products.AddRange(products);
        await _context.SaveChangesAsync(cancellationToken);

        // Create 10 sample orders with order items
        var random = new Random(42);
        var statuses = new[] { OrderStatus.Draft, OrderStatus.Pending, OrderStatus.Confirmed, OrderStatus.Processing, OrderStatus.Shipped, OrderStatus.Completed };
        var paymentStatuses = new[] { PaymentStatus.Unpaid, PaymentStatus.PartialPaid, PaymentStatus.Paid };

        for (int i = 1; i <= 10; i++)
        {
            var customer = customers[random.Next(customers.Count)];
            var orderDate = DateTime.Today.AddDays(-random.Next(1, 30));
            var status = statuses[random.Next(statuses.Length)];
            var paymentStatus = paymentStatuses[random.Next(paymentStatuses.Length)];

            var order = new Order
            {
                OrderNumber = $"ORD-{DateTime.Now:yyyyMM}-{i:D4}",
                OrderDate = orderDate,
                CustomerId = customer.Id,
                CustomerName = customer.Name,
                Status = status,
                PaymentStatus = paymentStatus,
                PaymentMethod = (PaymentMethod)random.Next(3),
                TaxRate = 5m,
                ShippingAddress = customer.Address,
                ShippingCity = customer.City,
                ExpectedDeliveryDate = orderDate.AddDays(random.Next(3, 14)),
                Notes = i % 3 == 0 ? "Urgent, please prioritize" : null
            };

            // Add 1-5 random order items
            var itemCount = random.Next(1, 6);
            var usedProducts = new HashSet<int>();

            for (int j = 1; j <= itemCount; j++)
            {
                Product product;
                do
                {
                    product = products[random.Next(products.Count)];
                } while (usedProducts.Contains(product.Id));

                usedProducts.Add(product.Id);

                var quantity = random.Next(1, 10);
                var discountPercent = random.Next(0, 3) * 5; // 0%, 5%, or 10%

                order.Items.Add(new OrderItem
                {
                    LineNumber = j,
                    ProductId = product.Id,
                    ProductCode = product.Code,
                    ProductName = product.Name,
                    Unit = product.Unit,
                    Quantity = quantity,
                    UnitPrice = product.Price,
                    DiscountPercent = discountPercent
                });
            }

            // Calculate totals
            order.CalculateTotals();

            // Set paid amount based on payment status
            order.PaidAmount = paymentStatus switch
            {
                PaymentStatus.Paid => order.TotalAmount,
                PaymentStatus.PartialPaid => Math.Round(order.TotalAmount * 0.5m, 0),
                _ => 0
            };

            _context.Orders.Add(order);
        }

        await _context.SaveChangesAsync(cancellationToken);
    }
}
