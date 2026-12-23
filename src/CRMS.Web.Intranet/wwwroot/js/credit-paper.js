// Rich-text editor for the RH-SHF credit paper (Quill 2, loaded from cdnjs in App.razor).
//
// Blazor renders an empty host <div> and never renders anything inside it; this script builds the
// toolbar and editor inside that host, so the two never fight over the same DOM. One editor per host
// id. The toolbar is limited to what the paper's PDF can print.
window.crmsCreditPaper = (function () {
    const editors = {};

    const toolbar = [
        [{ header: [3, false] }],
        ['bold', 'italic', 'underline'],
        [{ list: 'ordered' }, { list: 'bullet' }],
        ['clean'],
    ];

    function create(hostId, deltaJson, readOnly, dotnetRef) {
        destroy(hostId);
        const host = document.getElementById(hostId);
        if (!host || typeof Quill === 'undefined') return false;

        const box = document.createElement('div');
        host.appendChild(box);
        const quill = new Quill(box, {
            theme: 'snow',
            readOnly: !!readOnly,
            modules: { toolbar: readOnly ? false : toolbar },
        });
        try { quill.setContents(JSON.parse(deltaJson || '{"ops":[]}'), 'silent'); } catch (e) { quill.setText(''); }

        // Tell Blazor once that the text changed, so it can mark the paper unsaved.
        let reported = false;
        quill.on('text-change', function (delta, old, source) {
            if (source !== 'user' || reported || !dotnetRef) return;
            reported = true;
            dotnetRef.invokeMethodAsync('NarrativeEdited');
        });

        editors[hostId] = quill;
        return true;
    }

    function getContents(hostId) {
        const quill = editors[hostId];
        return quill ? JSON.stringify(quill.getContents()) : null;
    }

    function destroy(hostId) {
        delete editors[hostId];
        const host = document.getElementById(hostId);
        if (host) host.innerHTML = '';
    }

    // Table cells grow taller as the officer types, keeping their column width. (CSS field-sizing
    // widens the box instead, because the table may grow sideways.)
    document.addEventListener('input', function (e) {
        const cell = e.target;
        if (!cell.classList || !cell.classList.contains('credit-paper-cell')) return;
        cell.style.height = 'auto';
        cell.style.height = cell.scrollHeight + 2 + 'px';
    });

    return { create: create, getContents: getContents, destroy: destroy };
})();
