// Các hàm JavaScript dùng chung cho luồng Thu mua & Kho nguyên liệu (Purchase & Inbound Flow)

var PURCHASE_MAX_QUANTITY = 10000000;   // 10.000.000 kg
var PURCHASE_MAX_UNIT_PRICE = 100000000; // 100.000.000 VNĐ/kg

function openPmModal(id) {
    var el = document.getElementById(id);
    if (el) el.classList.add('open');
}

function closePmModal(id) {
    var el = document.getElementById(id);
    if (el) el.classList.remove('open');
}

function formatDotNumber(val) {
    var digits = String(val || '').replace(/\D/g, '').replace(/^0+/, '');
    if (!digits) return '';
    return digits.replace(/\B(?=(\d{3})+(?!\d))/g, '.');
}

function formatIntegerPriceInput(input, maxVal) {
    if (!input) return;
    var maxLimit = maxVal || Number(input.getAttribute('data-max')) || PURCHASE_MAX_UNIT_PRICE;
    var maxDigits = String(maxLimit).length;
    var digits = String(input.value || '').replace(/\D/g, '').replace(/^0+/, '');
    if (!digits) {
        input.value = '';
        return;
    }
    if (digits.length > maxDigits || Number(digits) > maxLimit) {
        digits = String(maxLimit);
    }
    input.value = formatDotNumber(digits);
}

function blockInvalidNumberKeys(e) {
    if (!e) return;
    if (e.key === 'e' || e.key === 'E' || e.key === '+' || e.key === '-') {
        e.preventDefault();
    }
}

function limitQuantityInput(input, maxVal) {
    if (!input) return;
    var maxLimit = maxVal || Number(input.getAttribute('data-max')) || PURCHASE_MAX_QUANTITY;
    var maxIntDigits = String(Math.floor(maxLimit)).length;
    var raw = String(input.value || '');
    if (!raw) return;

    var cleaned = raw.replace(/[^0-9.]/g, '');
    var parts = cleaned.split('.');
    var intPart = parts[0].replace(/^0+(?=\d)/, '');
    var decPart = parts.length > 1 ? parts.slice(1).join('').slice(0, 2) : null;

    if (intPart.length > maxIntDigits) {
        input.value = String(maxLimit);
        return;
    }

    var candidate = decPart !== null ? (intPart + '.' + decPart) : intPart;
    var num = parseFloat(candidate);
    if (!isNaN(num) && num > maxLimit) {
        input.value = String(maxLimit);
        return;
    }
    if (candidate !== raw) {
        input.value = candidate;
    }
}

function formatLocalDateTimeForInput(date) {
    var d = date || new Date();
    var pad = function (n) { return n < 10 ? '0' + n : '' + n; };
    return d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate())
        + 'T' + pad(d.getHours()) + ':' + pad(d.getMinutes());
}

function formatBytes(bytes) {
    if (bytes < 1024) return bytes + ' B';
    if (bytes < 1024 * 1024) return (bytes / 1024).toFixed(1) + ' KB';
    return (bytes / (1024 * 1024)).toFixed(2) + ' MB';
}

function previewInputImage(input, wrapId, imgId, nameId) {
    var wrap = document.getElementById(wrapId);
    var img = document.getElementById(imgId);
    var nameEl = document.getElementById(nameId);
    if (!input || !wrap || !img) return;
    if (img.dataset.objectUrl) {
        URL.revokeObjectURL(img.dataset.objectUrl);
        delete img.dataset.objectUrl;
    }
    var file = input.files && input.files[0];
    if (!file || !file.type || file.type.indexOf('image/') !== 0) {
        img.removeAttribute('src');
        if (nameEl) nameEl.textContent = '';
        wrap.style.display = 'none';
        return;
    }
    var objUrl = URL.createObjectURL(file);
    img.dataset.objectUrl = objUrl;
    img.src = objUrl;
    if (nameEl) nameEl.textContent = file.name + ' (' + formatBytes(file.size) + ')';
    wrap.style.display = 'block';
}

function clearInputImage(inputId, wrapId, imgId, nameId) {
    var input = document.getElementById(inputId);
    var wrap = document.getElementById(wrapId);
    var img = document.getElementById(imgId);
    var nameEl = document.getElementById(nameId);
    if (img && img.dataset.objectUrl) {
        URL.revokeObjectURL(img.dataset.objectUrl);
        delete img.dataset.objectUrl;
    }
    if (input) input.value = '';
    if (img) img.removeAttribute('src');
    if (nameEl) nameEl.textContent = '';
    if (wrap) wrap.style.display = 'none';
}

document.addEventListener('keydown', function (e) {
    if (e.key === 'Escape') {
        document.querySelectorAll('.pm-overlay.open').forEach(function (m) {
            m.classList.remove('open');
        });
    }
});

