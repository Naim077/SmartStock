// Shared jQuery interactions and UI behaviors across all database-backed MVC views.
(function ($) {
    'use strict';

    const SSUI = {
        formatNumber: function (value, decimals) {
            const d = typeof decimals === 'number' ? decimals : 2;
            const num = Number(value) || 0;
            return num.toLocaleString('en-US', {
                minimumFractionDigits: d,
                maximumFractionDigits: d
            });
        },

        showToast: function (message, variant) {
            const $region = $('#toast-region');
            if (!$region.length || !message) return;

            const iconId = variant === 'warning' ? '#i-alert' : '#i-check-circle';
            const cls = variant === 'warning' ? 'toast toast-warning' : 'toast';
            const $toast = $('<div>', { class: cls })
                .append($('<svg class="icon" aria-hidden="true"><use href="' + iconId + '"></use></svg>'))
                .append($('<span>').text(message))
                .append(
                    $('<button>', {
                        type: 'button',
                        class: 'icon-button',
                        'aria-label': 'Dismiss notification'
                    })
                        .html('<svg class="icon" aria-hidden="true"><use href="#i-close"></use></svg>')
                        .on('click', function () {
                            $toast.remove();
                        })
                );

            $region.append($toast);
            window.setTimeout(function () {
                $toast.fadeOut(180, function () {
                    $toast.remove();
                });
            }, 4200);
        },

        openModal: function (options) {
            const modalEl = document.getElementById('app-modal');
            if (!modalEl) return;

            const $modal = $(modalEl);
            const $title = $('#modal-title');
            const $body = $('#modal-body');
            const $error = $('#modal-error');
            const $cancel = $('#modal-cancel');
            const $submit = $('#modal-submit');
            const $form = $('#modal-form');

            $title.text(options.title || 'Details');
            $body.empty().append(options.body || '');
            $error.prop('hidden', true).text('');

            $cancel.text(options.cancelText || 'Cancel').toggle(!options.hideCancel);
            $submit
                .text(options.confirmText || 'Confirm')
                .removeClass('button-primary button-danger')
                .addClass(options.danger ? 'button-danger' : 'button-primary')
                .toggle(!options.hideConfirm);

            $form.off('submit.ssmodal').on('submit.ssmodal', function (e) {
                e.preventDefault();
                if (typeof options.onConfirm === 'function') {
                    options.onConfirm();
                }
                if (typeof modalEl.close === 'function') {
                    modalEl.close();
                }
            });

            if (typeof modalEl.showModal === 'function') {
                modalEl.showModal();
            }
        },

        closeModal: function () {
            const modalEl = document.getElementById('app-modal');
            if (modalEl && modalEl.open && typeof modalEl.close === 'function') {
                modalEl.close();
            }
        }
    };

    window.SSUI = SSUI;

    $(function () {
        // Header notification popover: load scoped previews only when the bell is opened.
        const notificationMenu = document.querySelector('[data-notification-menu]');
        if (notificationMenu) {
            const toggle = notificationMenu.querySelector('#notification-toggle');
            const popover = notificationMenu.querySelector('#notification-popover');
            const preview = notificationMenu.querySelector('[data-notification-preview]');
            const unreadLabel = notificationMenu.querySelector('[data-popover-unread]');
            let previewLoaded = false;
            let previewRequest = null;

            const closePopover = () => {
                popover.hidden = true;
                toggle.setAttribute('aria-expanded', 'false');
            };
            const loadPreview = async () => {
                if (previewLoaded || previewRequest) return previewRequest;
                previewRequest = (async () => {
                    preview.textContent = 'Checking for updates…';
                    try {
                        const response = await fetch(toggle.dataset.previewUrl, {
                            credentials: 'same-origin',
                            cache: 'no-store',
                            headers: { 'Accept': 'application/json' }
                        });
                        if (!response.ok) throw new Error('Unable to load notifications.');
                        const data = await response.json();
                        const items = Array.isArray(data.items) ? data.items : [];
                        unreadLabel.textContent = Math.max(0, Number(data.unreadCount) || 0) + ' unread';
                        preview.replaceChildren();
                        if (!items.length) {
                            const empty = document.createElement('div');
                            empty.className = 'notification-preview-empty';
                            const title = document.createElement('strong');
                            title.textContent = 'You are all caught up';
                            const detail = document.createElement('div');
                            detail.textContent = 'No active inventory alerts.';
                            empty.append(title, detail);
                            preview.append(empty);
                        } else {
                            items.forEach(item => {
                                const link = document.createElement('a');
                                link.className = 'notification-preview-item' + (item.isRead ? '' : ' is-unread');
                                link.href = toggle.dataset.indexUrl;
                                const dot = document.createElement('span');
                                dot.className = 'notification-preview-dot';
                                dot.setAttribute('aria-hidden', 'true');
                                const copy = document.createElement('span');
                                copy.className = 'notification-preview-copy';
                                const title = document.createElement('strong');
                                title.textContent = item.title || 'Inventory alert';
                                const message = document.createElement('span');
                                message.textContent = item.message || '';
                                const time = document.createElement('time');
                                time.textContent = item.raisedAt || '';
                                copy.append(title, message, time);
                                link.append(dot, copy);
                                preview.append(link);
                            });
                        }
                        previewLoaded = true;
                    } catch {
                        preview.textContent = 'Notifications could not be loaded. Open the notification centre to retry.';
                        previewLoaded = false;
                    } finally {
                        previewRequest = null;
                    }
                })();
                return previewRequest;
            };
            toggle.addEventListener('click', async () => {
                const opening = popover.hidden;
                popover.hidden = !opening;
                toggle.setAttribute('aria-expanded', String(opening));
                if (opening) await loadPreview();
            });
            document.addEventListener('click', event => {
                if (!notificationMenu.contains(event.target)) closePopover();
            });
            document.addEventListener('keydown', event => {
                if (event.key === 'Escape' && !popover.hidden) {
                    closePopover();
                    toggle.focus();
                }
            });
        }

        // Keep the employee notification badge fresh without a full page reload.
        const notificationButton = document.querySelector('[data-unread-count-url]');
        if (notificationButton) {
            const notificationBadge = notificationButton.querySelector('[data-unread-count]');
            const countUrl = notificationButton.getAttribute('data-unread-count-url');
            let requestInFlight = false;

            const refreshUnreadCount = async function () {
                if (document.visibilityState === 'hidden' || requestInFlight || !countUrl) return;
                requestInFlight = true;
                try {
                    const response = await fetch(countUrl, {
                        method: 'GET',
                        credentials: 'same-origin',
                        cache: 'no-store',
                        headers: { 'Accept': 'application/json' }
                    });
                    if (!response.ok) return;

                    const payload = await response.json();
                    const unreadCount = Number.isFinite(Number(payload.count))
                        ? Math.max(0, Math.floor(Number(payload.count)))
                        : 0;
                    if (notificationBadge) {
                        notificationBadge.textContent = unreadCount > 99 ? '99+' : String(unreadCount);
                        notificationBadge.hidden = unreadCount === 0;
                    }
                    const label = unreadCount > 0
                        ? 'Notifications, ' + unreadCount + ' unread'
                        : 'Notifications';
                    notificationButton.setAttribute('aria-label', label);
                    notificationButton.setAttribute('title', label);
                } catch (error) {
                    // Keep the last known count if the network is temporarily unavailable.
                } finally {
                    requestInFlight = false;
                }
            };

            refreshUnreadCount();
            window.setInterval(refreshUnreadCount, 30000);
            document.addEventListener('visibilitychange', function () {
                if (document.visibilityState === 'visible') refreshUnreadCount();
            });
            window.addEventListener('pageshow', refreshUnreadCount);
        }

        // Mobile sidebar drawer controls.
        const $sidebar = $('#sidebar');
        const $backdrop = $('#sidebar-backdrop');
        const $toggle = $('#mobile-nav-toggle');

        const drawerQuery = window.matchMedia('(max-width: 900px)');

        function setSidebarOpen(open, restoreFocus) {
            if (!drawerQuery.matches) {
                $sidebar.removeClass('is-open').prop('inert', false).attr('aria-hidden', 'false');
                $toggle.attr('aria-expanded', 'false').attr('aria-label', 'Open navigation');
                $('body').removeClass('sidebar-open');
                $backdrop.removeClass('is-visible').prop('hidden', true);
                return;
            }

            $sidebar.toggleClass('is-open', open);
            $sidebar.prop('inert', !open).attr('aria-hidden', String(!open));
            $toggle.attr('aria-expanded', String(open));
            $toggle.attr('aria-label', open ? 'Close navigation' : 'Open navigation');
            $('body').toggleClass('sidebar-open', open);

            if (open) {
                $backdrop.prop('hidden', false);
                window.requestAnimationFrame(function () {
                    $backdrop.addClass('is-visible');
                    const $firstLink = $sidebar.find('a[href], button:not(:disabled)').filter(':visible').first();
                    if ($firstLink.length) $firstLink.trigger('focus');
                });
            } else {
                $backdrop.removeClass('is-visible');
                window.setTimeout(function () {
                    if (!$backdrop.hasClass('is-visible')) $backdrop.prop('hidden', true);
                }, 240);

                if (restoreFocus !== false) $toggle.trigger('focus');
            }
        }

        function syncSidebarViewport() {
            if (drawerQuery.matches) {
                if (!$sidebar.hasClass('is-open')) {
                    $sidebar.prop('inert', true).attr('aria-hidden', 'true');
                }
            } else {
                $sidebar.removeClass('is-open').prop('inert', false).attr('aria-hidden', 'false');
                $toggle.attr('aria-expanded', 'false').attr('aria-label', 'Open navigation');
                $('body').removeClass('sidebar-open');
                $backdrop.removeClass('is-visible').prop('hidden', true);
            }
        }

        syncSidebarViewport();

        $toggle.on('click', function () {
            setSidebarOpen(!$sidebar.hasClass('is-open'), true);
        });

        $backdrop.on('click', function () {
            setSidebarOpen(false, true);
        });

        $sidebar.find('.sidebar-nav a').on('click', function () {
            if (drawerQuery.matches) setSidebarOpen(false, false);
        });

        $(window).on('resize', syncSidebarViewport);

        // Keyboard shortcuts: '/' focuses global product search; Escape closes overlays.
        $(document).on('keydown', function (e) {
            if (drawerQuery.matches && $sidebar.hasClass('is-open') && e.key === 'Tab') {
                const focusable = $sidebar.find('a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])')
                    .filter(':visible').toArray();
                if (focusable.length) {
                    const first = focusable[0];
                    const last = focusable[focusable.length - 1];
                    if (e.shiftKey && document.activeElement === first) {
                        e.preventDefault();
                        last.focus();
                    } else if (!e.shiftKey && document.activeElement === last) {
                        e.preventDefault();
                        first.focus();
                    }
                } else {
                    e.preventDefault();
                }
            }

            if (e.key === '/' && !$(e.target).is('input, textarea, select, [contenteditable="true"]')) {
                const $search = $('#global-search');
                if ($search.length) {
                    e.preventDefault();
                    $search.trigger('focus').trigger('select');
                }
            } else if (e.key === 'Escape') {
                $('details.profile-menu[open]').removeAttr('open');
                if (drawerQuery.matches && $sidebar.hasClass('is-open')) setSidebarOpen(false, true);
                SSUI.closeModal();
            }
        });

        // Close profile dropdown when clicking outside.
        $(document).on('click', function (e) {
            if (!$(e.target).closest('details.profile-menu').length) {
                $('details.profile-menu[open]').removeAttr('open');
            }
        });

        // Modal close triggers and backdrop click.
        $(document).on('click', '[data-close-modal]', function () {
            SSUI.closeModal();
        });

        $('#app-modal').on('click', function (e) {
            if (e.target === this) {
                SSUI.closeModal();
            }
        });

        // Native-modal confirmation for [data-confirm] forms/buttons.
        $(document).on('click', '[data-confirm]', function (e) {
            const $trigger = $(this);
            const $form = $trigger.closest('form');
            if (!$form.length || $trigger.data('confirmed') === true) {
                return;
            }

            e.preventDefault();
            const title = $trigger.attr('data-confirm-title') || 'Confirm action';
            const message = $trigger.attr('data-confirm') || 'Are you sure you want to proceed?';
            const confirmText = $trigger.attr('data-confirm-action') || 'Confirm';
            const isDanger = $trigger.attr('data-confirm-danger') === 'true';

            const $content = $('<div class="confirmation">')
                .append(
                    $('<div class="confirmation-icon">')
                        .html('<svg class="icon" aria-hidden="true"><use href="' + (isDanger ? '#i-alert' : '#i-check-circle') + '"></use></svg>')
                )
                .append($('<p>').text(message));

            SSUI.openModal({
                title: title,
                body: $content,
                confirmText: confirmText,
                cancelText: 'Cancel',
                danger: isDanger,
                onConfirm: function () {
                    $trigger.data('confirmed', true);
                    $form.trigger('submit');
                }
            });
        });

        // Reusable Quick View details modal for [data-quick-view] triggers.
        $(document).on('click', '[data-quick-view]', function () {
            const $btn = $(this);
            const title = $btn.attr('data-qv-title') || 'Record details';
            const rawDetails = $btn.attr('data-qv-items');
            if (!rawDetails) return;

            let pairs;
            try {
                pairs = JSON.parse(rawDetails);
            } catch {
                return;
            }

            const $list = $('<dl class="qv-details">');
            $.each(pairs, function (_, item) {
                $list.append($('<dt>').text(item.label || ''));
                $list.append($('<dd>').text(item.value === null || item.value === undefined || item.value === '' ? '—' : String(item.value)));
            });

            SSUI.openModal({
                title: title,
                body: $list,
                cancelText: 'Close',
                hideConfirm: true
            });
        });

        // Client-side instant table search for tables with [data-table-filter].
        $(document).on('input', '[data-table-filter]', function () {
            const $input = $(this);
            const targetSelector = $input.attr('data-table-filter');
            const term = ($input.val() || '').toString().trim().toLowerCase();
            const $rows = $(targetSelector).find('tbody tr[data-filter-row]');

            let visible = 0;
            $rows.each(function () {
                const $row = $(this);
                const text = $row.text().toLowerCase();
                const match = !term || text.indexOf(term) !== -1;
                $row.toggle(match);
                if (match) visible++;
            });

            const countSelector = $input.attr('data-filter-count');
            if (countSelector) {
                $(countSelector).text(visible + ' shown');
            }
        });

        // Prevent accidental duplicate form submissions on valid POST forms.
        $(document).on('submit', 'form[method="post"]', function () {
            const $form = $(this);
            if ($form.data('submitting') === true) {
                return false;
            }
            if (typeof $form.valid === 'function' && !$form.valid()) {
                return false;
            }
            $form.data('submitting', true);
            $form.find('button[type="submit"]').prop('disabled', true);
            window.setTimeout(function () {
                $form.data('submitting', false);
                $form.find('button[type="submit"]').prop('disabled', false);
            }, 3000);
            return true;
        });
    });
})(jQuery);
