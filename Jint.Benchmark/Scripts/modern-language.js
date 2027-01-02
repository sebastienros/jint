// The parts of JavaScript since ES2015 that most scripts use: classes, accessors, closures, destructuring,
// spread, default parameters, template literals, Map, Set, iterators, generators and the array methods.
class Item {
    constructor(name, price, quantity = 1) {
        this.name = name;
        this.price = price;
        this.quantity = quantity;
    }

    get total() { return this.price * this.quantity; }

    describe() { return `${this.name} x${this.quantity}`; }
}

class DiscountedItem extends Item {
    constructor(name, price, quantity, discount) {
        super(name, price, quantity);
        this.discount = discount;
    }

    get total() { return super.total - this.discount; }

    describe() { return `${super.describe()} (-${this.discount})`; }
}

class Cart {
    constructor(items) { this.items = items; }

    *[Symbol.iterator]() {
        for (const item of this.items) {
            yield item;
        }
    }
}

function* range(from, to) {
    for (let i = from; i < to; i++) {
        yield i;
    }
}

const names = ['apple', 'bread', 'cheese', 'dates', 'eggs', 'flour', 'grapes'];
const createItem = i => i % 3 === 0
    ? new DiscountedItem(names[i % names.length], i % 50 + 1, i % 4 + 1, 1)
    : new Item(names[i % names.length], i % 50 + 1, i % 4 + 1);

const summarize = cart => {
    const totals = new Map();
    const labels = new Set();
    for (const item of cart) {
        const { name, total } = item;
        totals.set(name, (totals.get(name) || 0) + total);
        labels.add(item.describe());
    }

    const lines = [...totals]
        .filter(([, total]) => total > 100)
        .sort(([, a], [, b]) => b - a)
        .map(([name, total], index) => ({ name, total, index }));
    const [first, ...rest] = lines;
    const best = Object.assign({}, first, { count: rest.length + 1 });
    return { best, labels: labels.size, sum: lines.reduce((sum, { total }) => sum + total, 0) };
};

let checksum = 0;
for (let round = 0; round < 20; round++) {
    const cart = new Cart(Array.from(range(round, round + 500), createItem));
    const { best: { total, count }, labels, sum } = summarize(cart);
    checksum += total + count + labels + sum;
}
checksum;
