// 計算用型は共通ライブラリに集約し、HTTP/保存処理から利用する。
global using ReceiptCalculationInput = Monetail.Domain.Receipts.ReceiptCalculationInput;
global using ReceiptCalculationGroup = Monetail.Domain.Receipts.ReceiptCalculationGroup;
global using ReceiptCalculationDetail = Monetail.Domain.Receipts.ReceiptCalculationDetail;
global using ReceiptAmounts = Monetail.Domain.Receipts.ReceiptAmounts;
global using ReceiptGroupAmounts = Monetail.Domain.Receipts.ReceiptGroupAmounts;
global using ReceiptDetailAmounts = Monetail.Domain.Receipts.ReceiptDetailAmounts;
global using ReceiptTaxSubtotal = Monetail.Domain.Receipts.ReceiptTaxSubtotal;
global using ReceiptValidationException = Monetail.Domain.Receipts.ReceiptValidationException;
