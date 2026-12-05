(function () {
    // Mobile sidebar toggle
    const sidebar = document.getElementById('prismSidebar');
    const toggleBtn = document.getElementById('sidebarToggleBtn');
    const backdrop = document.getElementById('prismBackdrop');

    function closeSidebar() {
        if (sidebar) sidebar.classList.remove('open');
        if (backdrop) backdrop.classList.remove('show');
        if (toggleBtn) toggleBtn.setAttribute('aria-expanded', 'false');
    }

    if (toggleBtn && sidebar && backdrop) {
        toggleBtn.addEventListener('click', function () {
            const isOpen = sidebar.classList.toggle('open');
            backdrop.classList.toggle('show', isOpen);
            toggleBtn.setAttribute('aria-expanded', isOpen ? 'true' : 'false');
        });
        backdrop.addEventListener('click', closeSidebar);
        document.addEventListener('keydown', function (e) {
            if (e.key === 'Escape' && sidebar.classList.contains('open')) {
                closeSidebar();
            }
        });
    }

    // Drag and drop file upload
    const dropzone = document.getElementById('prismDropzone');
    const fileInput = document.getElementById('uploadFileInput');
    const selectedFilesList = document.getElementById('selectedFilesList');
    const uploadSubmitBtn = document.getElementById('uploadSubmitBtn');
    const uploadForm = document.getElementById('prismUploadForm');
    const uploadProgressWrap = document.getElementById('uploadProgressWrap');

    function renderSelectedFiles(files) {
        if (!selectedFilesList) return;
        selectedFilesList.innerHTML = '';
        if (!files || files.length === 0) {
            selectedFilesList.classList.add('d-none');
            if (uploadSubmitBtn) uploadSubmitBtn.disabled = true;
            return;
        }

        selectedFilesList.classList.remove('d-none');
        if (uploadSubmitBtn) uploadSubmitBtn.disabled = false;

        Array.from(files).forEach(function (file) {
            const item = document.createElement('div');
            item.className = 'd-flex align-items-center justify-content-between py-1 px-2 border rounded bg-white mb-1 small';
            const sizeKb = file.size < 1024 * 1024
                ? Math.max(1, Math.round(file.size / 1024)) + ' KB'
                : (file.size / (1024 * 1024)).toFixed(2) + ' MB';

            const nameSpan = document.createElement('span');
            nameSpan.className = 'text-truncate me-2 fw-medium';
            nameSpan.textContent = file.name;

            const sizeSpan = document.createElement('span');
            sizeSpan.className = 'text-muted flex-shrink-0';
            sizeSpan.textContent = sizeKb;

            item.appendChild(nameSpan);
            item.appendChild(sizeSpan);
            selectedFilesList.appendChild(item);
        });
    }

    if (dropzone && fileInput) {
        dropzone.addEventListener('click', function () {
            fileInput.click();
        });

        dropzone.addEventListener('keydown', function (e) {
            if (e.key === 'Enter' || e.key === ' ') {
                e.preventDefault();
                fileInput.click();
            }
        });

        fileInput.addEventListener('change', function () {
            renderSelectedFiles(fileInput.files);
        });

        ['dragenter', 'dragover'].forEach(function (eventName) {
            dropzone.addEventListener(eventName, function (e) {
                e.preventDefault();
                e.stopPropagation();
                dropzone.classList.add('is-dragover');
            });
        });

        ['dragleave', 'drop'].forEach(function (eventName) {
            dropzone.addEventListener(eventName, function (e) {
                e.preventDefault();
                e.stopPropagation();
                dropzone.classList.remove('is-dragover');
            });
        });

        dropzone.addEventListener('drop', function (e) {
            const dt = e.dataTransfer;
            if (dt && dt.files && dt.files.length > 0) {
                fileInput.files = dt.files;
                renderSelectedFiles(dt.files);
            }
        });
    }

    if (uploadForm && uploadSubmitBtn) {
        uploadForm.addEventListener('submit', function () {
            uploadSubmitBtn.disabled = true;
            uploadSubmitBtn.innerHTML = '<span class="spinner-border spinner-border-sm me-2" role="status" aria-hidden="true"></span>Uploading & Processing...';
            if (uploadProgressWrap) {
                uploadProgressWrap.classList.remove('d-none');
            }
        });
    }

    // Ask Knowledge loading state and prompt chips
    const askForm = document.getElementById('prismAskForm');
    const askSubmitBtn = document.getElementById('askSubmitBtn');
    const questionInput = document.getElementById('questionInput');

    if (askForm && askSubmitBtn) {
        askForm.addEventListener('submit', function () {
            if (questionInput && questionInput.value.trim().length > 0) {
                askSubmitBtn.disabled = true;
                askSubmitBtn.innerHTML = '<span class="spinner-border spinner-border-sm me-2" role="status" aria-hidden="true"></span>Retrieving & Answering...';
            }
        });
    }

    if (questionInput && askForm) {
        questionInput.addEventListener('keydown', function (e) {
            if ((e.ctrlKey || e.metaKey) && e.key === 'Enter' && questionInput.value.trim().length > 0) {
                e.preventDefault();
                askForm.requestSubmit();
            }
        });
    }

    document.querySelectorAll('.prism-prompt-chip[data-prompt]').forEach(function (btn) {
        btn.addEventListener('click', function () {
            if (questionInput) {
                questionInput.value = btn.getAttribute('data-prompt') || '';
                questionInput.focus();
            }
        });
    });

    // Delete confirmation modal wiring
    const deleteModal = document.getElementById('deleteDocumentModal');
    if (deleteModal) {
        deleteModal.addEventListener('show.bs.modal', function (event) {
            const trigger = event.relatedTarget;
            if (!trigger) return;
            const docId = trigger.getAttribute('data-doc-id');
            const docName = trigger.getAttribute('data-doc-name');
            const idInput = document.getElementById('deleteDocumentIdInput');
            const nameLabel = document.getElementById('deleteDocumentNameLabel');
            if (idInput) idInput.value = docId || '';
            if (nameLabel) nameLabel.textContent = docName || 'this document';
        });
    }
})();
