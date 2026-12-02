(() => {
    const modal = document.getElementById('qc-result');
    if (!modal) return;

    const color = modal.querySelector('#ResultInput_PelletColor');
    const colorError = modal.querySelector('#qc-color-error');
    function showError(element, message) {
        if (!element) return;
        element.textContent = message;
        element.hidden = !message;
    }
    function checkColor() {
        if (!color) return;
        const cleaned = color.value.replace(/[^\p{L}\p{M}\s]/gu, '');
        const rejected = cleaned !== color.value;
        if (rejected) color.value = cleaned;
        showError(colorError, rejected ? 'Màu sắc viên chỉ được nhập chữ và khoảng trắng.' : '');
    }
    color?.addEventListener('input', event => { if (!event.isComposing) checkColor(); });
    color?.addEventListener('compositionend', checkColor);
    color?.addEventListener('change', checkColor);

    function numericField(id, errorId, max, label, min) {
        const field = modal.querySelector(id);
        const error = modal.querySelector(errorId);
        if (!field) return;
        const onlyNumbers = `${label} chỉ được nhập số.`;
        function check() {
            const value = field.valueAsNumber;
            let message = '';
            if (field.validity.badInput) message = onlyNumbers;
            else if (!Number.isNaN(value) && (value < min || value > max))
                message = `${label} phải ${min === 0 ? 'từ 0' : 'lớn hơn 0'} đến ${max === 5000 ? '5.000 cm' : '100%'}.`;
            else if (field.validity.stepMismatch) message = `${label} có tối đa 2 chữ số thập phân.`;
            field.setCustomValidity(message);
            showError(error, message);
        }
        field.addEventListener('keydown', event => {
            if (!event.ctrlKey && !event.metaKey && !event.altKey && event.key.length === 1 && !/^[0-9.,]$/.test(event.key)) {
                event.preventDefault();
                showError(error, onlyNumbers);
            }
        });
        field.addEventListener('beforeinput', event => {
            if (event.inputType === 'insertText' && event.data && /[^0-9.,]/.test(event.data)) {
                event.preventDefault();
                showError(error, onlyNumbers);
            }
        });
        field.addEventListener('paste', event => {
            if (!/^\d+(?:[.,]\d{0,2})?$/.test(event.clipboardData.getData('text').trim())) {
                event.preventDefault();
                showError(error, onlyNumbers);
            }
        });
        field.addEventListener('input', check);
        field.addEventListener('change', check);
    }
    numericField('#ResultInput_PelletLengthCm', '#qc-length-error', 5000, 'Độ dài viên', 0.01);
    numericField('#ResultInput_AshPercent', '#qc-ash-error', 100, 'Độ tro', 0);

    const image = modal.querySelector('#qc-result-image');
    const imageName = modal.querySelector('#qc-result-image-name');
    function showImageName() {
        const files = [...image.files];
        imageName.textContent = files.length === 0 ? 'Chưa chọn ảnh' : files.length === 1 ? files[0].name : `Đã chọn ${files.length} ảnh`;
        image.setCustomValidity(files.length > 10 ? 'Vui lòng chọn tối đa 10 ảnh.' : '');
    }
    image?.addEventListener('change', showImageName);

    const request = modal.querySelector('#ResultInput_RequestId');
    if (request) {
        const shift = modal.querySelector('#qc-result-shift');
        const lot = modal.querySelector('#qc-result-lot');
        const date = modal.querySelector('#qc-result-date');
        const submit = modal.querySelector('button[type="submit"]');
        const error = modal.querySelector('[data-qc-result-error]');
        const retryId = request.value;
        const lotOptions = [...request.options].slice(1);
        const fields = [...request.form.querySelectorAll('[name^="ResultInput."]')].filter(field => field !== request);
        const retryValues = fields.map(field => field.value);
        let currentId = retryId;

        function showLot() {
            const selected = request.selectedOptions[0];
            lot.value = request.value ? selected.textContent : '';
            date.value = selected?.dataset.date ?? '';
            submit.disabled = !request.value;
            if (request.value === currentId) return;
            currentId = request.value;
            fields.forEach((field, index) => {
                field.value = currentId && currentId === retryId ? retryValues[index] : '';
                field.dispatchEvent(new Event('change', { bubbles: true }));
            });
            image.value = '';
            showImageName();
            if (error) error.hidden = true;
        }

        function showShift(requestId = '') {
            for (const option of lotOptions) {
                option.hidden = option.disabled = option.dataset.shift !== shift.value;
            }
            request.disabled = !shift.value;
            request.value = requestId;
            request.dispatchEvent(new Event('change', { bubbles: true }));
        }

        shift.addEventListener('change', () => showShift());
        request.addEventListener('change', showLot);
        showShift(retryId);
        modal.addEventListener('show.bs.modal', event => {
            const requestId = event.relatedTarget?.dataset.requestId;
            if (!requestId) return;
            const selected = lotOptions.find(option => option.value === requestId);
            shift.value = selected?.dataset.shift ?? '';
            shift.dispatchEvent(new Event('change', { bubbles: true }));
            showShift(requestId);
        });
    }

    if (modal.dataset.reopen === 'true') {
        bootstrap.Modal.getOrCreateInstance(modal).show();
    }
})();
