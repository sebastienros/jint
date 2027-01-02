// Two functions that a .NET host calls many times on one engine.
function price(quantity, unitPrice, country) {
    var net = quantity * unitPrice;
    var discount = quantity >= 100 ? 0.1 : quantity >= 10 ? 0.05 : 0;
    var tax = country === 'FI' ? 0.255 : country === 'DE' ? 0.19 : 0;
    return net * (1 - discount) * (1 + tax);
}

function summarizeOrder(json) {
    var order = JSON.parse(json);
    var total = 0;
    for (var i = 0; i < order.lines.length; i++) {
        total += order.lines[i].quantity * order.lines[i].unitPrice;
    }
    return JSON.stringify({ id: order.id, lines: order.lines.length, total: total });
}
