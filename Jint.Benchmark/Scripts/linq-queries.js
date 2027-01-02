// Queries with linq.js, which ComparisonScripts puts in front of this file.
var orders = Enumerable.range(0, 1000).select(function (i) {
    return { id: i, customer: 'customer' + i % 37, amount: i * 7919 % 1000, open: i % 3 === 0 };
}).toArray();

var checksum = 0;
for (var round = 0; round < 5; round++) {
    var best = Enumerable.from(orders)
        .where(function (order) { return order.open && order.amount > 100; })
        .groupBy(function (order) { return order.customer; })
        .select(function (group) {
            return { customer: group.key(), total: group.sum(function (order) { return order.amount; }) };
        })
        .orderByDescending(function (row) { return row.total; })
        .take(10)
        .toArray();
    checksum += best.length + best[0].total + best[9].total;
}
checksum;
