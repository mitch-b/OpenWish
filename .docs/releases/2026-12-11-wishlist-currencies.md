# Currencies for wishlist prices and budgets

Choose a currency when adding or editing a gift price, event budget, or gift
exchange budget. Product capture keeps the currency when the product source
provides it. A self-hosted instance can set `OpenWishSettings__DefaultCurrency`
for new prices and budgets.

Gift Plan groups totals by currency and compares a gift to a budget in the
same currency. CSV exports include currency codes. Existing prices and budgets
keep their amounts and are marked USD during the database upgrade.
