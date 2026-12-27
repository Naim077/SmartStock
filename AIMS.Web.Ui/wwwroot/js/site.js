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
        // Mobile sidebar drawer controls.
        const $sidebar = $('#sidebar');
        const $backdrop = $('#sidebar-backdrop');
        const $toggle = $('#mobile-nav-toggle');

        function setSidebarOpen(open) {
            $sidebar.toggleClass('is-open', open);
            $toggle.attr('aria-expanded', String(open));
            $toggle.attr('aria-label', open ? 'Close navigation' : 'Open navigation');
            $('body').toggleClass('sidebar-open', open);

            if (open) {
                $backdrop.prop('hidden', false);
                window.requestAnimationFrame(function () {
                    $backdrop.addClass('is-visible');
                });
            } else {
                $backdrop.removeClass('is-visible');
                window.setTimeout(function () {
                    if (!$backdrop.hasClass('is-visible')) {
                        $backdrop.prop('hidden', true);
                    }
                }, 260);
            }
        }

        $toggle.on('click', function () {
            setSidebarOpen(!$sidebar.hasClass('is-open'));
        });

        $backdrop.on('click', function () {
            setSidebarOpen(false);
            $toggle.trigger('focus');
        });

        $sidebar.find('.sidebar-nav a').on('click', function () {
            if (window.matchMedia('(max-width: 900px)').matches) {
                setSidebarOpen(false);
            }
        });

        $(window).on('resize', function () {
            if (window.innerWidth > 900 && $sidebar.hasClass('is-open')) {
                setSidebarOpen(false);
            }
        });

        // Keyboard shortcuts: '/' focuses global product search; Escape closes overlays.
        $(document).on('keydown', function (e) {
            if (e.key === '/' && !$(e.target).is('input, textarea, select')) {
                const $search = $('#global-search');
                if ($search.length) {
                    e.preventDefault();
                    $search.trigger('focus').trigger('select');
                }
            } else if (e.key === 'Escape') {
                $('details.profile-menu[open]').removeAttr('open');
                setSidebarOpen(false);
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
