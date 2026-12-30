(function bootDamageVoucher() {
    if (!window.jQuery) {
        window.setTimeout(bootDamageVoucher, 50);
        return;
    }

    (function ($) {
        'use strict';

        var selectedRow = null;
        var resolvingItem = false;
        var storeResolveRequest = null;
        var nextNoRequest = null;
        var language = (($('#hdnLanguage').val() || 'en') + '').toLowerCase();
        var isAdmin = (($('#hdnIsAdmin').val() || 'false') + '').toLowerCase() === 'true';
        var MIN_GRID_ROWS = 5;

        function isArabic() {
            return language.indexOf('ar') === 0;
        }

        function t(en, ar) {
            return isArabic() ? ar : en;
        }

        function url(id) {
            return $('#' + id).val();
        }

        function pick(obj) {
            for (var i = 1; i < arguments.length; i++) {
                var key = arguments[i];
                if (obj && obj[key] !== undefined && obj[key] !== null) return obj[key];
                var camel = key.charAt(0).toLowerCase() + key.slice(1);
                if (obj && obj[camel] !== undefined && obj[camel] !== null) return obj[camel];
            }
            return '';
        }

        function esc(value) {
            return (value === undefined || value === null ? '' : value.toString())
                .replace(/&/g, '&amp;')
                .replace(/</g, '&lt;')
                .replace(/>/g, '&gt;')
                .replace(/"/g, '&quot;');
        }

        function num(value) {
            var parsed = parseFloat((value || '0').toString().replace(/,/g, '').trim());
            return isNaN(parsed) ? 0 : parsed;
        }

        function money(value) {
            return num(value).toFixed(3);
        }

        function pad(value) {
            return value < 10 ? '0' + value : value;
        }

        function formatDate(value) {
            if (!value) return '';

            if (typeof value === 'string' && value.indexOf('/Date(') === 0) {
                var ticks = parseInt(value.replace('/Date(', '').replace(')/', ''), 10);
                var mvcDate = new Date(ticks);
                return pad(mvcDate.getDate()) + '-' + pad(mvcDate.getMonth() + 1) + '-' + mvcDate.getFullYear();
            }

            if (typeof value === 'string' && /^\d{4}-\d{2}-\d{2}/.test(value)) {
                return value.substring(8, 10) + '-' + value.substring(5, 7) + '-' + value.substring(0, 4);
            }

            var date = new Date(value);
            if (isNaN(date.getTime())) return value.toString().substring(0, 10);
            return pad(date.getDate()) + '-' + pad(date.getMonth() + 1) + '-' + date.getFullYear();
        }

        function currentMode() {
            return (($('#hdnTransType').val() || 'New') + '').toUpperCase();
        }

        function currentEditVoucherNo() {
            if (currentMode() !== 'EDIT') return 0;
            return parseInt($('#txtTransNo').val() || '0', 10) || 0;
        }

        function getEditNoParameter() {
            return currentMode() === 'EDIT' ? currentEditVoucherNo() : 0;
        }

        function readAjaxError(xhr, fallback) {
            if (xhr && xhr.responseJSON && xhr.responseJSON.message) return xhr.responseJSON.message;
            if (xhr && xhr.responseText) return xhr.responseText;
            return fallback;
        }

        function abortRequest(request) {
            if (request && request.readyState !== 4) request.abort();
        }

        function sameCode(left, right) {
            return $.trim(left || '').toLowerCase() === $.trim(right || '').toLowerCase();
        }

        function focusField(selector, selectText) {
            var $field = selector && selector.jquery ? selector : $(selector);
            $field = $field.filter(':visible:not(:disabled)').first();
            if (!$field.length) return;

            window.setTimeout(function () {
                try {
                    if ($field[0] && $field[0].scrollIntoView) {
                        $field[0].scrollIntoView({ behavior: 'smooth', block: 'center', inline: 'nearest' });
                    }
                } catch (ignore) { }

                $field.trigger('focus');
                if (selectText !== false && $field.is('input[type="text"],input:not([type]),textarea')) {
                    $field.trigger('select');
                }
            }, 140);
        }

        function focusAfterModal(modalSelector, fieldSelector) {
            var $modal = $(modalSelector);
            if ($modal.hasClass('show') || $modal.hasClass('in') || $modal.is(':visible')) {
                $modal.one('hidden.bs.modal.dvFocus', function () {
                    focusField(fieldSelector);
                });
            } else {
                focusField(fieldSelector);
            }
        }

        function hideModalAndFocus(modalSelector, fieldSelector) {
            var $modal = $(modalSelector);
            $modal.off('hidden.bs.modal.dvNext');

            if ($modal.hasClass('show') || $modal.hasClass('in') || $modal.is(':visible')) {
                $modal.one('hidden.bs.modal.dvNext', function () {
                    focusField(fieldSelector);
                });
                $modal.modal('hide');
            } else {
                focusField(fieldSelector);
            }
        }

        function showError(message, fieldId) {
            message = message || t('Something went wrong.', 'حدث خطأ.');
            $('#dvPageMessage').removeClass('success info').addClass('error').text(message).show();

            if (fieldId) {
                var cleanFieldId = fieldId.replace('#', '');
                var fieldSelector = '#' + cleanFieldId;
                $(fieldSelector).addClass('tv-error');
                $('.tv-field-error[data-for="' + cleanFieldId + '"]').text(message);
                focusField(fieldSelector);
            }

            if (window.toastr) toastr.error(message);
        }

        function showRowError(message, $field) {
            showError(message);
            if ($field && $field.length) {
                $field.addClass('tv-error');
                focusField($field, true);
            }
        }

        function showMessage(message) {
            message = message || t('Done.', 'تم.');
            $('#dvPageMessage').removeClass('error info').addClass('success').text(message).show();
            if (window.toastr) toastr.success(message);
        }

        function clearMessages() {
            $('#dvPageMessage').removeClass('error success info').empty().hide();
            $('.tv-error').removeClass('tv-error');
            $('.tv-field-error').empty();
            $('#itemStoreWarning,#uomItemWarning').hide();
            if (window.toastr) toastr.clear();
        }

        function setMode(mode, status) {
            mode = (mode || 'NEW').toUpperCase();
            status = (status || '').toUpperCase();

            $('#hdnTransType').val(mode === 'EDIT' ? 'Edit' : 'New');
            $('#hdnLoadedStatus').val(status);
            $('#txtStatus').val(status);
            $('#btnSaveText').text(mode === 'EDIT' ? t('Update', 'تحديث') : t('Save', 'حفظ'));

            var isCancelled = status === 'CANCELLED';
            var lockStore = mode === 'EDIT' || isCancelled;

            $('#txtStoreCode').prop('readonly', !isAdmin || lockStore);
            $('#btnStoreSearch').prop('disabled', !isAdmin || lockStore);

            $('#btnSave').prop('disabled', isCancelled);
            $('#btnInvDelete').prop('disabled', mode !== 'EDIT' || isCancelled);
            $('#btnAddRow,#btnDeleteRow').prop('disabled', isCancelled);
            $('#txtTransDate,#btnTransDatePicker,#txtSupplierCode,#btnSupplierSearch,#txtReferenceNo,#txtReferenceDate,#btnReferenceDatePicker,#txtDescription,#ddlInvoiceType,#txtRemarks,#chkChecked').prop('disabled', isCancelled);
            $('#DamageVoucherTable input,#DamageVoucherTable button').prop('disabled', isCancelled);
        }

        function rowTemplate(data) {
            data = data || {};
            return '' +
                '<tr>' +
                '<td class="ln text-center"></td>' +
                '<td><div class="tv-cell-group">' +
                '<input type="text" class="form-control input-sm item-code" maxlength="20" autocomplete="off" value="' + esc(pick(data, 'ProductNo', 'productNo')) + '" />' +
                '<button type="button" class="btn-row-item" title="' + t('Search Item', 'بحث صنف') + '"><span class="tv-search-icon">&#128269;</span></button>' +
                '</div><input type="hidden" class="product-no" value="' + esc(pick(data, 'ProductNo', 'productNo')) + '" />' +
                '<input type="hidden" class="barcode" value="' + esc(pick(data, 'Barcode', 'barcode')) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm item-name readonly-blue" readonly value="' + esc(pick(data, 'ItemName', 'itemName')) + '" /></td>' +
                '<td><div class="tv-cell-group">' +
                '<input type="text" class="form-control input-sm uom-name readonly-blue" readonly value="' + esc(pick(data, 'UomName', 'uomName')) + '" />' +
                '<button type="button" class="btn-row-uom" title="' + t('UOM Details', 'تفاصيل الوحدة') + '"><span class="tv-search-icon">&#128269;</span></button>' +
                '</div><input type="hidden" class="uomid" value="' + esc(pick(data, 'Uomid', 'uomid') || 0) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right qty" maxlength="12" inputmode="decimal" autocomplete="off" value="' + money(pick(data, 'Qty', 'qty')) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right packing readonly-blue" readonly value="' + money(pick(data, 'Packing', 'packing') || 1) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right unit-cost readonly-blue" readonly value="' + money(pick(data, 'UnitCost', 'unitCost')) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right unit-price readonly-blue" readonly value="' + money(pick(data, 'UnitPrice', 'unitPrice')) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right piece-price readonly-blue" readonly value="0.000" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right line-total-cost readonly-blue" readonly value="0.000" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right line-total-sale readonly-blue" readonly value="0.000" /></td>' +
                '<td><input type="text" class="form-control input-sm supp-code readonly-blue" readonly value="' + esc(pick(data, 'SupplierCode', 'supplierCode')) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm supp-name readonly-blue" readonly value="' + esc(pick(data, 'SupplierName', 'supplierName')) + '" />' +
                '<input type="hidden" class="balance" value="' + money(pick(data, 'Balance', 'balance')) + '" /></td>' +
                '</tr>';
        }

        function addRow(data) {
            $('#DamageVoucherTable tbody').append(rowTemplate(data));
            renumberRows();
            recalcAll();
        }

        function renumberRows() {
            $('#DamageVoucherTable tbody tr').each(function (index) {
                $(this).find('.ln').text(index + 1);
            });
        }

        function clearRow($row, keepTypedCode) {
            var typedCode = keepTypedCode ? $.trim($row.find('.item-code').val()) : '';
            $row.find('.product-no,.barcode,.item-name,.uom-name,.supp-code,.supp-name').val('');
            $row.find('.uomid').val('0');
            $row.find('.qty,.unit-cost,.unit-price,.piece-price,.line-total-cost,.line-total-sale,.balance').val('0.000');
            $row.find('.packing').val('1.000');
            $row.find('.item-code').val(typedCode);
            $row.removeData('resolved-code');
            recalcAll();
        }

        function resetGridRows() {
            selectedRow = null;
            $('#DamageVoucherTable tbody').empty();
            for (var i = 0; i < MIN_GRID_ROWS; i++) addRow();
        }

        function recalcRow($row) {
            var qty = num($row.find('.qty').val());
            var packing = num($row.find('.packing').val());
            var cost = num($row.find('.unit-cost').val());
            var price = num($row.find('.unit-price').val());
            var balance = num($row.find('.balance').val());

            $row.find('.piece-price').val(money(packing > 0 ? price / packing : price));
            $row.find('.line-total-cost').val(money(qty * cost));
            $row.find('.line-total-sale').val(money(qty * price));
            $row.find('.qty').toggleClass('tv-error', qty > 0 && qty > balance);
        }

        function recalcAll() {
            var totalCost = 0;
            var totalSale = 0;

            $('#DamageVoucherTable tbody tr').each(function () {
                var $row = $(this);
                recalcRow($row);
                totalCost += num($row.find('.line-total-cost').val());
                totalSale += num($row.find('.line-total-sale').val());
            });

            $('#txtNetCost,#txtGrandTotalCost').val(money(totalCost));
            $('#txtNetSale,#txtGrandTotalSale').val(money(totalSale));
        }

        function clearVoucher() {
            clearMessages();
            selectedRow = null;

            $('#txtYear').val($('#hdnFinancialYear').val());
            $('#txtTransDate,#txtReferenceDate').val($('#hdnToday').val());
            $('#txtTransNo,#txtSupplierCode,#txtSupplierName,#txtReferenceNo,#txtDescription,#txtRemarks,#txtStatus').val('');
            $('#txtItemSupplier').val('');
            $('#txtSupplierCode').data('resolved-supplier-code', '').data('resolving', false);
            $('#ddlInvoiceType').val('Credit');
            $('#chkChecked').prop('checked', false);
            $('#txtNetCost,#txtGrandTotalCost,#txtNetSale,#txtGrandTotalSale').val('0.000');

            if (isAdmin) {
                $('#txtStoreCode,#txtStoreName').val('');
                $('#txtStoreCode').data('resolved-store-code', '');
            } else {
                var loginStoreCode = $.trim($('#hdnLoginStoreCode').val());
                $('#txtStoreCode').val(loginStoreCode);
                $('#txtStoreName').val($.trim($('#hdnLoginStoreName').val()));
                $('#txtStoreCode').data('resolved-store-code', loginStoreCode);
            }

            resetGridRows();

            setMode('NEW', '');
            if (!isAdmin && $.trim($('#txtStoreCode').val()) && $.trim($('#txtStoreName').val())) {
                getNextNo('#txtTransDate');
            } else {
                $('#txtTransNo').val('');
                focusField('#txtStoreCode');
            }
        }

        function getNextNo(nextFieldSelector) {
            var storeCode = $.trim($('#txtStoreCode').val());
            var storeName = $.trim($('#txtStoreName').val());

            if (!storeCode || !storeName || currentMode() === 'EDIT') {
                if (currentMode() !== 'EDIT') $('#txtTransNo').val('');
                return;
            }

            abortRequest(nextNoRequest);
            $('#txtTransNo').val('');

            var requestedStoreCode = storeCode;
            nextNoRequest = $.get(url('urlNextDamageNo'), { fromStoreCode: requestedStoreCode })
                .done(function (response) {
                    if (!sameCode($('#txtStoreCode').val(), requestedStoreCode) || currentMode() !== 'NEW') return;

                    if (pick(response, 'success', 'Success') === true) {
                        $('#txtTransNo').val(pick(response, 'voucherNo', 'VoucherNo'));
                        if (nextFieldSelector) focusField(nextFieldSelector);
                    } else {
                        $('#txtTransNo').val('');
                        showError(pick(response, 'message', 'Message'), 'txtStoreCode');
                    }
                })
                .fail(function (xhr, status) {
                    if (status === 'abort') return;
                    if (!sameCode($('#txtStoreCode').val(), requestedStoreCode)) return;
                    $('#txtTransNo').val('');
                    showError(readAjaxError(xhr, t('Unable to get next transaction number.', 'تعذر الحصول على رقم الحركة التالي.')), 'txtStoreCode');
                });
        }

        function ensureStoreSelected() {
            var code = $.trim($('#txtStoreCode').val());
            var name = $.trim($('#txtStoreName').val());
            if (!code || !name) {
                showError(t('Select valid Store first.', 'اختر مخزناً صحيحاً أولاً.'), 'txtStoreCode');
                return false;
            }
            return true;
        }

        function openStoreModal() {
            if (currentMode() === 'EDIT' || !isAdmin) return;
            $('#txtStoreSearchCode,#txtStoreSearchName').val('');
            $('#tblStoreSearch tbody').empty();
            searchStores();
            $('#StoreModal').modal('show');
            window.setTimeout(function () { $('#txtStoreSearchCode').focus(); }, 250);
        }

        function searchStores() {
            $.get(url('urlSearchStores'), {
                code: $('#txtStoreSearchCode').val(),
                name: $('#txtStoreSearchName').val()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    showError(pick(response, 'message', 'Message'));
                    return;
                }

                var rows = pick(response, 'data', 'Data') || [];
                var html = '';
                $.each(rows, function (_, store) {
                    html += '<tr class="store-row" tabindex="0" data-code="' + esc(pick(store, 'StoreCode', 'storeCode')) + '" data-name="' + esc(pick(store, 'StoreName', 'storeName')) + '">' +
                        '<td>' + esc(pick(store, 'StoreCode', 'storeCode')) + '</td>' +
                        '<td>' + esc(pick(store, 'StoreName', 'storeName')) + '</td></tr>';
                });
                if (!html) html = '<tr><td colspan="2" class="text-center">' + esc(t('No store found.', 'لم يتم العثور على مخزن.')) + '</td></tr>';
                $('#tblStoreSearch tbody').html(html);

                var $firstStore = $('#tblStoreSearch tbody .store-row:first');
                if ($firstStore.length) $firstStore.addClass('modal-selected-row');
            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Unable to load stores.', 'تعذر تحميل المخازن.')));
            });
        }

        function setStore(code, name) {
            clearMessages();
            var previous = $.trim($('#txtStoreCode').data('resolved-store-code') || '');
            code = $.trim(code || '');
            name = $.trim(name || '');

            if (!code || !name) {
                showError(t('Select a valid Store.', 'اختر مخزناً صحيحاً.'), 'txtStoreCode');
                return false;
            }

            $('#txtStoreCode').val(code).data('resolved-store-code', code);
            $('#txtStoreName').val(name);
            $('#txtStoreCode').removeClass('tv-error');
            $('.tv-field-error[data-for="txtStoreCode"]').empty();


            try {
                $('#StoreModal').modal('hide');
            } catch (e) {
                // Fallback agar normal jquery modal('hide') crash kare
                $('#StoreModal').removeClass('show').css('display', 'none');
                $('.modal-backdrop').remove();
                $('body').removeClass('modal-open').css('overflow', '');
            }
            //if (!sameCode(previous, code)) {
            //    abortRequest(nextNoRequest);
            //    $('#txtTransNo').val('');
            //    resetGridRows();
            //}

            if (currentMode() === 'NEW') {
                getNextNo();
                focusAfterModal('#StoreModal', '#txtTransDate');
            } else {
                $('#StoreModal').modal('hide');
            }

            return true;
        }

        function handleStoreCodeInput(value) {
            if (!isAdmin || currentMode() === 'EDIT') return;

            var enteredCode = $.trim(value || '');
            var resolvedCode = $.trim($('#txtStoreCode').data('resolved-store-code') || '');

            $('#txtStoreCode').removeClass('tv-error');
            $('.tv-field-error[data-for="txtStoreCode"]').empty();

            if (!enteredCode) {
                abortRequest(storeResolveRequest);
                abortRequest(nextNoRequest);
                $('#txtStoreName,#txtTransNo').val('');
                $('#txtStoreCode').data('resolved-store-code', '');
                if (resolvedCode) resetGridRows();
                return;
            }

            if (resolvedCode && !sameCode(enteredCode, resolvedCode)) {
                abortRequest(storeResolveRequest);
                abortRequest(nextNoRequest);
                $('#txtStoreName,#txtTransNo').val('');
                $('#txtStoreCode').data('resolved-store-code', '');
                resetGridRows();
            }
        }

        function clearInvalidStore(message) {
            abortRequest(nextNoRequest);
            $('#txtStoreCode,#txtStoreName,#txtTransNo').val('');
            $('#txtStoreCode').data('resolved-store-code', '');
            resetGridRows();
            showError(message || t('Invalid Store Code.', 'كود المخزن غير صحيح.'), 'txtStoreCode');
        }

        function resolveStoreByCode(code, moveNext) {
            if (!isAdmin || currentMode() === 'EDIT') return;

            code = $.trim(code || '');
            var resolvedCode = $.trim($('#txtStoreCode').data('resolved-store-code') || '');

            if (!code) {
                abortRequest(storeResolveRequest);
                abortRequest(nextNoRequest);
                $('#txtStoreCode,#txtStoreName,#txtTransNo').val('');
                $('#txtStoreCode').data('resolved-store-code', '');
                if (resolvedCode) resetGridRows();
                showError(t('Store Code is required.', 'كود المخزن مطلوب.'), 'txtStoreCode');
                return;
            }

            if (sameCode(resolvedCode, code) && $.trim($('#txtStoreName').val())) {
                if (moveNext) focusField('#txtTransDate');
                return;
            }

            abortRequest(storeResolveRequest);
            var requestedCode = code;

            storeResolveRequest = $.get(url('urlSearchStores'), { code: requestedCode, name: '' })
                .done(function (response) {
                    if (!sameCode($('#txtStoreCode').val(), requestedCode)) return;

                    if (pick(response, 'success', 'Success') !== true) {
                        clearInvalidStore(pick(response, 'message', 'Message'));
                        return;
                    }

                    var rows = pick(response, 'data', 'Data') || [];
                    var match = null;
                    $.each(rows, function (_, store) {
                        if (sameCode(pick(store, 'StoreCode', 'storeCode'), requestedCode)) {
                            match = store;
                            return false;
                        }
                    });

                    if (!match) {
                        clearInvalidStore(t('Store not found.', 'المخزن غير موجود.'));
                        return;
                    }

                    setStore(pick(match, 'StoreCode', 'storeCode'), pick(match, 'StoreName', 'storeName'));
                })
                .fail(function (xhr, status) {
                    if (status === 'abort') return;
                    if (!sameCode($('#txtStoreCode').val(), requestedCode)) return;
                    clearInvalidStore(readAjaxError(xhr, t('Unable to validate store.', 'تعذر التحقق من المخزن.')));
                });
        }

        var supplierSearchRequest = null;
        var supplierResolveRequest = null;
        var supplierResolveCode = '';

        function openSupplierModal() {
            if ($('#hdnLoadedStatus').val() === 'CANCELLED') return;

            var currentSupplierCode = $.trim(
                $('#txtSupplierCode').data('resolved-supplier-code') || $('#txtSupplierCode').val()
            );

            $('#SupplierModal').data('current-supplier-code', currentSupplierCode);
            $('#txtSupplierSearchCode,#txtSupplierSearchName').val('');
            $('#tblSupplierSearch tbody').html(
                '<tr><td colspan="3" class="text-center">' +
                esc(t('Loading suppliers...', 'جار تحميل الموردين...')) +
                '</td></tr>'
            );

            searchSuppliers();
            $('#SupplierModal')
                .off('shown.bs.modal.dvSupplier')
                .one('shown.bs.modal.dvSupplier', function () {
                    focusField('#txtSupplierSearchCode');
                    
                    
                })
                .modal('show');
        }

        function searchSuppliers(selectFirstRow) {
            if (supplierSearchRequest && supplierSearchRequest.readyState !== 4) {
                supplierSearchRequest.abort();
            }

            $('#tblSupplierSearch tbody').html(
                '<tr><td colspan="3" class="text-center">' +
                esc(t('Loading suppliers...', 'جار تحميل الموردين...')) +
                '</td></tr>'
            );

            supplierSearchRequest = $.get(url('urlSearchDamageSuppliers'), {
                code: $.trim($('#txtSupplierSearchCode').val()),
                name: $.trim($('#txtSupplierSearchName').val())
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    $('#tblSupplierSearch tbody').html(
                        '<tr><td colspan="3" class="text-center text-danger">' +
                        esc(pick(response, 'message', 'Message')) +
                        '</td></tr>'
                    );
                    focusField('#txtSupplierSearchCode');
                    return;
                }

                var rows = pick(response, 'data', 'Data') || [];
                var html = '';
                $.each(rows, function (_, supplier) {
                    html += '<tr class="supplier-row" tabindex="0" data-code="' + esc(pick(supplier, 'SupplierCode', 'supplierCode')) + '" data-name="' + esc(pick(supplier, 'SupplierName', 'supplierName')) + '">' +
                        '<td>' + esc(pick(supplier, 'SupplierCode', 'supplierCode')) + '</td>' +
                        '<td>' + esc(pick(supplier, 'SupplierName', 'supplierName')) + '</td>' +
                        '<td>' + esc(pick(supplier, 'Phone', 'phone')) + '</td></tr>';
                });

                if (!html) {
                    html = '<tr><td colspan="3" class="text-center">' +
                        esc(t('No supplier found.', 'لم يتم العثور على مورد.')) +
                        '</td></tr>';
                }

                $('#tblSupplierSearch tbody').html(html);

                var currentSupplierCode = $.trim($('#SupplierModal').data('current-supplier-code') || '');
                var $rows = $('#tblSupplierSearch tbody .supplier-row');
                var $selected = $();

                if (currentSupplierCode) {
                    $selected = $rows.filter(function () {
                        return sameCode($(this).data('code'), currentSupplierCode);
                    }).first();
                }

                if (!$selected.length) $selected = $rows.first();

                if ($selected.length) {
                    $selected.addClass('modal-selected-row');
                    if (selectFirstRow === true) $selected.trigger('focus');
                } else {
                    focusField('#txtSupplierSearchCode');
                }
            }).fail(function (xhr, status) {
                if (status === 'abort') return;
                var message = readAjaxError(xhr, t('Unable to load suppliers.', 'تعذر تحميل الموردين.'));
                $('#tblSupplierSearch tbody').html(
                    '<tr><td colspan="3" class="text-center text-danger">' +
                    esc(message) +
                    '</td></tr>'
                );
                focusField('#txtSupplierSearchCode');
            });
        }

        function selectCurrentSupplierRow() {
            var $row = $('#tblSupplierSearch tbody .supplier-row.modal-selected-row:first');
            if (!$row.length) $row = $('#tblSupplierSearch tbody .supplier-row:first');

            if (!$row.length) {
                showError(t('Select a supplier first.', 'اختر المورد أولاً.'));
                focusField('#txtSupplierSearchCode');
                return false;
            }

            setSupplier($row.data('code'), $row.data('name'));
            return true;
        }

        function currentGridSupplierCode() {
            var code = '';
            $('#DamageVoucherTable tbody tr').each(function () {
                var rowCode = $.trim($(this).find('.supp-code').val());
                if (rowCode) {
                    code = rowCode;
                    return false;
                }
            });
            return code;
        }

        function hasSelectedItems() {
            var found = false;
            $('#DamageVoucherTable tbody tr').each(function () {
                if ($.trim($(this).find('.product-no').val()) || $.trim($(this).find('.barcode').val())) {
                    found = true;
                    return false;
                }
            });
            return found;
        }

        function setSupplier(code, name) {
            clearMessages();
            code = $.trim(code || '');
            name = $.trim(name || '');

            var previousSupplierCode = $.trim(
                $('#txtSupplierCode').data('resolved-supplier-code') || currentGridSupplierCode()
            );

            if (previousSupplierCode && !sameCode(previousSupplierCode, code) && hasSelectedItems()) {
                resetGridRows();
            }

            $('#txtSupplierCode').val(code);
            $('#txtSupplierName').val(name);
            $('#txtItemSupplier').val(code);
            $('#txtSupplierCode').data('resolved-supplier-code', code);
            $('#SupplierModal').data('current-supplier-code', code);
            hideModalAndFocus('#SupplierModal', '#txtReferenceNo');
            return true;
        }

        function resolveSupplierByCode(code, moveNext) {
            code = $.trim(code || '');

            if (!code) {
                if (hasSelectedItems()) resetGridRows();

                $('#txtSupplierName,#txtItemSupplier').val('');
                $('#txtSupplierCode').data('resolved-supplier-code', '');
                $('#SupplierModal').data('current-supplier-code', '');
                if (moveNext) focusField('#txtReferenceNo');
                return;
            }

            var alreadyResolved = $.trim($('#txtSupplierCode').data('resolved-supplier-code') || '');
            if (alreadyResolved.toLowerCase() === code.toLowerCase() && $.trim($('#txtSupplierName').val())) {
                if (moveNext) focusField('#txtReferenceNo');
                return;
            }

            if (supplierResolveRequest && supplierResolveRequest.readyState !== 4) {
                supplierResolveRequest.abort();
            }

            supplierResolveCode = code;
            $('#txtSupplierCode').data('resolving', true);

            supplierResolveRequest = $.get(url('urlResolveDamageSupplier'), { code: code })
                .done(function (response) {
                    if ($.trim($('#txtSupplierCode').val()).toLowerCase() !== supplierResolveCode.toLowerCase()) return;

                    if (pick(response, 'success', 'Success') !== true) {
                        $('#txtSupplierName,#txtItemSupplier').val('');
                        $('#txtSupplierCode').data('resolved-supplier-code', '');
                        showError(pick(response, 'message', 'Message'), 'txtSupplierCode');
                        return;
                    }

                    var supplier = pick(response, 'data', 'Data');
                    if (!supplier) {
                        $('#txtSupplierName,#txtItemSupplier').val('');
                        $('#txtSupplierCode').data('resolved-supplier-code', '');
                        showError(t('Invalid Supplier Code.', 'كود المورد غير صحيح.'), 'txtSupplierCode');
                        return;
                    }

                    var selected = setSupplier(
                        pick(supplier, 'SupplierCode', 'supplierCode'),
                        pick(supplier, 'SupplierName', 'supplierName')
                    );

                    if (selected && moveNext) focusField('#txtReferenceNo');
                })
                .fail(function (xhr, status) {
                    if (status === 'abort') return;
                    $('#txtSupplierName,#txtItemSupplier').val('');
                    $('#txtSupplierCode').data('resolved-supplier-code', '');
                    showError(readAjaxError(xhr, t('Unable to validate supplier.', 'تعذر التحقق من المورد.')), 'txtSupplierCode');
                })
                .always(function () {
                    $('#txtSupplierCode').data('resolving', false);
                });
        }

        function openItemModal($row) {
            if (!ensureStoreSelected() || $('#hdnLoadedStatus').val() === 'CANCELLED') return;
            selectedRow = $row;
            $('#txtItemSearchTerm').val($.trim($row.find('.item-code').val()));
            $('#txtItemSupplier').val($.trim($('#txtSupplierCode').val())).prop('readonly', true);
            $('#tblItemSearch tbody').empty();
            $('#ItemModal').modal('show');
            searchItems();
            window.setTimeout(function () { $('#txtItemSearchTerm').focus(); }, 250);
        }

        function searchItems() {
            if (!ensureStoreSelected()) return;
            $.get(url('urlSearchDamageItems'), {
                term: $('#txtItemSearchTerm').val(),
                fromStoreCode: $('#txtStoreCode').val(),
                supplierCode: $.trim($('#txtSupplierCode').val()),
                cost: $('#txtItemCost').val(),
                sale: $('#txtItemSale').val(),
                editVoucherNo: getEditNoParameter()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    showError(pick(response, 'message', 'Message'));
                    return;
                }
                renderItemRows(pick(response, 'data', 'Data') || []);
            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Unable to load items.', 'تعذر تحميل الأصناف.')));
            });
        }

        function buildDataRow(className, item, includeItemColumns) {
            var productNo = pick(item, 'ProductNo', 'productNo');
            var barcode = pick(item, 'Barcode', 'barcode');
            var itemName = pick(item, 'ItemName', 'itemName');
            var uomid = pick(item, 'Uomid', 'uomid');
            var uomName = pick(item, 'UomName', 'uomName');
            var packing = pick(item, 'Packing', 'packing');
            var unitCost = pick(item, 'UnitCost', 'unitCost');
            var unitPrice = pick(item, 'UnitPrice', 'unitPrice');
            var supplierCode = pick(item, 'SupplierCode', 'supplierCode');
            var supplierName = pick(item, 'SupplierName', 'supplierName');
            var balance = pick(item, 'Balance', 'balance');

            var attrs = ' data-productno="' + esc(productNo) + '"' +
                ' data-barcode="' + esc(barcode) + '"' +
                ' data-itemname="' + esc(itemName) + '"' +
                ' data-uomid="' + esc(uomid) + '"' +
                ' data-uomname="' + esc(uomName) + '"' +
                ' data-packing="' + esc(packing) + '"' +
                ' data-unitcost="' + esc(unitCost) + '"' +
                ' data-unitprice="' + esc(unitPrice) + '"' +
                ' data-suppliercode="' + esc(supplierCode) + '"' +
                ' data-suppliername="' + esc(supplierName) + '"' +
                ' data-balance="' + esc(balance) + '"';

            if (includeItemColumns) {
                return '<tr class="' + className + '"' + attrs + '>' +
                    '<td>' + esc(productNo) + '</td><td>' + esc(itemName) + '</td><td>' + esc(barcode) + '</td><td>' + esc(uomName) + '</td>' +
                    '<td class="text-right">' + money(packing || 1) + '</td><td class="text-right">' + money(unitCost) + '</td><td class="text-right">' + money(unitPrice) + '</td>' +
                    '<td>' + esc(supplierCode) + '</td><td>' + esc(supplierName) + '</td><td class="text-right">' + money(balance) + '</td></tr>';
            }

            return '<tr class="' + className + '"' + attrs + '>' +
                '<td>' + esc(barcode) + '</td><td>' + esc(uomName) + '</td><td class="text-right">' + money(packing || 1) + '</td>' +
                '<td class="text-right">' + money(unitCost) + '</td><td class="text-right">' + money(unitPrice) + '</td><td class="text-right">' + money(balance) + '</td></tr>';
        }

        function renderItemRows(data) {
            var html = '';
            if (!data.length) {
                $('#tblItemSearch tbody').html('<tr><td colspan="10" class="text-center">' + esc(t('No item found.', 'لم يتم العثور على صنف.')) + '</td></tr>');
                return;
            }
            $.each(data, function (_, item) { html += buildDataRow('item-row', item, true); });
            $('#tblItemSearch tbody').html(html);
        }

        function renderUomRows(data) {
            var html = '';
            if (!data.length) {
                $('#tblUomSearch tbody').html('<tr><td colspan="6" class="text-center">' + esc(t('No UOM found.', 'لم يتم العثور على وحدة.')) + '</td></tr>');
                return;
            }
            $.each(data, function (_, item) { html += buildDataRow('uom-row', item, false); });
            $('#tblUomSearch tbody').html(html);
        }

        function rowData($dataRow) {
            return {
                ProductNo: ($dataRow.data('productno') || '').toString(),
                Barcode: ($dataRow.data('barcode') || '').toString(),
                ItemName: ($dataRow.data('itemname') || '').toString(),
                Uomid: parseInt($dataRow.data('uomid') || '0', 10),
                UomName: ($dataRow.data('uomname') || '').toString(),
                Packing: num($dataRow.data('packing')),
                UnitCost: num($dataRow.data('unitcost')),
                UnitPrice: num($dataRow.data('unitprice')),
                SupplierCode: ($dataRow.data('suppliercode') || '').toString(),
                SupplierName: ($dataRow.data('suppliername') || '').toString(),
                Balance: num($dataRow.data('balance'))
            };
        }

        function duplicateLineExists(productNo, barcode, uomid, $currentRow) {
            var found = false;
            $('#DamageVoucherTable tbody tr').each(function () {
                var $row = $(this);
                if ($currentRow && $row[0] === $currentRow[0]) return;
                var existingBarcode = $.trim($row.find('.barcode').val()).toLowerCase();
                var existingUom = parseInt($row.find('.uomid').val() || '0', 10);
                if (existingBarcode === $.trim(barcode).toLowerCase() && existingUom === parseInt(uomid || '0', 10)) {
                    found = true;
                    return false;
                }
            });
            return found;
        }

        function bindItemToSelectedRow(data) {
            if (!selectedRow || !selectedRow.length) return false;

            var productNo = $.trim(data.ProductNo || '');
            var barcode = $.trim(data.Barcode || '');
            var uomid = parseInt(data.Uomid || '0', 10);
            var uomName = $.trim(data.UomName || '');
            var itemSupplierCode = $.trim(data.SupplierCode || '');
            var itemSupplierName = $.trim(data.SupplierName || '');
            var headerSupplierCode = $.trim($('#txtSupplierCode').val());

            if (headerSupplierCode && itemSupplierCode
                && headerSupplierCode.toLowerCase() !== itemSupplierCode.toLowerCase()) {
                $('#ItemModal,#UomModal').modal('hide');
                showRowError(t('This item belongs to Supplier ' + itemSupplierCode + '. Select an item for Supplier ' + headerSupplierCode + '.',
                    'هذا الصنف يتبع المورد ' + itemSupplierCode + '. اختر صنفاً للمورد ' + headerSupplierCode + '.'), selectedRow.find('.item-code'));
                return false;
            }

            if (!headerSupplierCode && itemSupplierCode) {
                $('#txtSupplierCode').val(itemSupplierCode).data('resolved-supplier-code', itemSupplierCode);
                $('#txtSupplierName').val(itemSupplierName);
                $('#txtItemSupplier').val(itemSupplierCode);
                headerSupplierCode = itemSupplierCode;
            }

            if (!productNo || !barcode || !uomid || !uomName) {
                $('#ItemModal,#UomModal').modal('hide');
                showRowError(t('Invalid Product/Barcode/UOM mapping. Select the item again.', 'ربط الصنف/الباركود/الوحدة غير صحيح. اختر الصنف مرة أخرى.'), selectedRow.find('.item-code'));
                return false;
            }

            if (duplicateLineExists(productNo, barcode, uomid, selectedRow)) {
                if (!$.trim(selectedRow.find('.product-no').val())) clearRow(selectedRow, false);
                $('#ItemModal,#UomModal').modal('hide');
                showRowError(t('This Product/Barcode/UOM is already selected.', 'تم اختيار هذا الصنف/الباركود/الوحدة مسبقاً.'), selectedRow.find('.item-code'));
                return false;
            }

            selectedRow.find('.item-code,.product-no').val(productNo);
            selectedRow.find('.barcode').val(barcode);
            selectedRow.find('.item-name').val(data.ItemName || '');
            selectedRow.find('.uomid').val(uomid);
            selectedRow.find('.uom-name').val(uomName);
            selectedRow.find('.packing').val(money(data.Packing || 1));
            selectedRow.find('.unit-cost').val(money(data.UnitCost));
            selectedRow.find('.unit-price').val(money(data.UnitPrice));
            selectedRow.find('.supp-code').val(headerSupplierCode || itemSupplierCode);
            selectedRow.find('.supp-name').val($.trim($('#txtSupplierName').val()) || itemSupplierName);
            selectedRow.find('.balance').val(money(data.Balance));
            selectedRow.data('resolved-code', productNo);
            if (num(selectedRow.find('.qty').val()) <= 0) selectedRow.find('.qty').val('1.000');
            recalcAll();
            return true;
        }

        function selectDataRow($dataRow, modalId) {
            if (bindItemToSelectedRow(rowData($dataRow))) {
                $(modalId).modal('hide');
                window.setTimeout(function () { selectedRow.find('.qty').focus().select(); }, 200);
            }
        }

        function resolveTypedItem($row) {
            if (resolvingItem || $('#hdnLoadedStatus').val() === 'CANCELLED') return;
            var typed = $.trim($row.find('.item-code').val());
            if (!typed) {
                clearRow($row, false);
                return;
            }
            if (!ensureStoreSelected()) return;
            if (($row.data('resolved-code') || '').toString().toLowerCase() === typed.toLowerCase() && $.trim($row.find('.barcode').val())) return;

            resolvingItem = true;
            $.get(url('urlResolveDamageItem'), {
                code: typed,
                fromStoreCode: $('#txtStoreCode').val(),
                supplierCode: $.trim($('#txtSupplierCode').val()),
                editVoucherNo: getEditNoParameter()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    clearRow($row, true);
                    showRowError(pick(response, 'message', 'Message'), $row.find('.item-code'));
                    return;
                }

                var data = pick(response, 'data', 'Data') || [];
                if (!data.length) {
                    clearRow($row, true);
                    showRowError(t('Item Code/Barcode not found.', 'لم يتم العثور على كود الصنف/الباركود.'), $row.find('.item-code'));
                    return;
                }

                selectedRow = $row;
                if (data.length === 1) {
                    if (bindItemToSelectedRow({
                        ProductNo: pick(data[0], 'ProductNo', 'productNo'), Barcode: pick(data[0], 'Barcode', 'barcode'), ItemName: pick(data[0], 'ItemName', 'itemName'),
                        Uomid: pick(data[0], 'Uomid', 'uomid'), UomName: pick(data[0], 'UomName', 'uomName'), Packing: pick(data[0], 'Packing', 'packing'),
                        UnitCost: pick(data[0], 'UnitCost', 'unitCost'), UnitPrice: pick(data[0], 'UnitPrice', 'unitPrice'), SupplierCode: pick(data[0], 'SupplierCode', 'supplierCode'),
                        SupplierName: pick(data[0], 'SupplierName', 'supplierName'), Balance: pick(data[0], 'Balance', 'balance')
                    })) {
                        focusField($row.find('.qty'));
                    }
                } else {
                    $('#txtItemSearchTerm').val(typed);
                    renderItemRows(data);
                    $('#ItemModal').modal('show');
                }
            }).fail(function (xhr) {
                clearRow($row, true);
                showRowError(readAjaxError(xhr, t('Unable to resolve item.', 'تعذر التحقق من الصنف.')), $row.find('.item-code'));
            }).always(function () {
                resolvingItem = false;
            });
        }

        function openUomModal($row) {
            if (!ensureStoreSelected() || $('#hdnLoadedStatus').val() === 'CANCELLED') return;
            var productNo = $.trim($row.find('.product-no').val());
            if (!productNo) {
                $('#UomModal').modal('hide');
                showRowError(t('Select item first.', 'اختر الصنف أولاً.'), $row.find('.item-code'));
                return;
            }

            selectedRow = $row;
            $.get(url('urlSearchDamageItemUoms'), {
                productNo: productNo,
                fromStoreCode: $('#txtStoreCode').val(),
                supplierCode: $.trim($('#txtSupplierCode').val()),
                editVoucherNo: getEditNoParameter()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    $('#UomModal').modal('hide');
                    showRowError(pick(response, 'message', 'Message'), $row.find('.item-code'));
                    return;
                }
                renderUomRows(pick(response, 'data', 'Data') || []);
                $('#UomModal').modal('show');
            }).fail(function (xhr) {
                $('#UomModal').modal('hide');
                showRowError(readAjaxError(xhr, t('Unable to load UOM details.', 'تعذر تحميل تفاصيل الوحدة.')), $row.find('.item-code'));
            });
        }

        function refreshBalance($row) {
            var barcode = $.trim($row.find('.barcode').val());
            var uomid = parseInt($row.find('.uomid').val() || '0', 10);
            if (!barcode || !uomid || !ensureStoreSelected()) return;

            $.get(url('urlGetDamageStoreBalance'), {
                storeCode: $('#txtStoreCode').val(),
                barcode: barcode,
                uomid: uomid,
                editVoucherNo: getEditNoParameter()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') === true) {
                    $row.find('.balance').val(money(pick(response, 'qty', 'Qty')));
                    recalcRow($row);
                }
            });
        }

        function refreshAllBalances() {
            $('#DamageVoucherTable tbody tr').each(function () {
                if ($.trim($(this).find('.barcode').val())) refreshBalance($(this));
            });
        }

        function collectRows() {
            var rows = [];
            $('#DamageVoucherTable tbody tr').each(function (index) {
                var $row = $(this);
                var typedCode = $.trim($row.find('.item-code').val());
                var productNo = $.trim($row.find('.product-no').val());
                var barcode = $.trim($row.find('.barcode').val());
                var qty = num($row.find('.qty').val());
                if (!typedCode && !productNo && !barcode && qty <= 0) return;

                rows.push({
                    SNo: index + 1,
                    TypedCode: typedCode,
                    ProductNo: productNo,
                    Barcode: barcode,
                    ItemName: $row.find('.item-name').val(),
                    Uomid: parseInt($row.find('.uomid').val() || '0', 10),
                    UomName: $row.find('.uom-name').val(),
                    Qty: qty,
                    Packing: num($row.find('.packing').val()) || 1,
                    UnitCost: num($row.find('.unit-cost').val()),
                    UnitPrice: num($row.find('.unit-price').val()),
                    SupplierCode: $row.find('.supp-code').val(),
                    SupplierName: $row.find('.supp-name').val(),
                    Balance: num($row.find('.balance').val()),
                    LineRemarks: ''
                });
            });
            return rows;
        }

        function validateVoucher() {
            clearMessages();
            if (!ensureStoreSelected()) return false;
            if (!validateDateField('txtTransDate', true)) return false;
            if (!validateDateField('txtReferenceDate', false)) return false;
            if (!$.trim($('#txtDescription').val())) {
                showError(t('Description is required.', 'الوصف مطلوب.'), 'txtDescription');
                return false;
            }
            if ($.trim($('#txtSupplierCode').val()) && !$.trim($('#txtSupplierName').val())) {
                showError(t('Select a valid Supplier Code.', 'اختر كود مورد صحيحاً.'), 'txtSupplierCode');
                return false;
            }
            if (!$('#chkChecked').is(':checked')) {
                showError(t('Please tick Checked before saving.', 'يرجى وضع علامة تم الفحص قبل الحفظ.'), 'chkChecked');
                return false;
            }

            var rows = collectRows();
            if (!rows.length) {
                showRowError(t('Add at least one item.', 'أضف صنفاً واحداً على الأقل.'), $('#DamageVoucherTable tbody tr:first .item-code'));
                return false;
            }

            var stockKeys = {};
            for (var i = 0; i < rows.length; i++) {
                var row = rows[i];
                if (!row.ProductNo) {
                    showRowError(t('Invalid or unresolved Item Code/Barcode in row ', 'كود الصنف أو الباركود غير صحيح أو غير مرتبط في الصف ') + (i + 1) + ': ' + (row.TypedCode || '') + '.', $('#DamageVoucherTable tbody tr').eq(i).find('.item-code'));
                    return false;
                }
                if (!row.Barcode) {
                    showRowError(t('Barcode is missing for item ', 'الباركود غير موجود للصنف ') + row.ProductNo + '.', $('#DamageVoucherTable tbody tr').eq(i).find('.item-code'));
                    return false;
                }
                if (!row.Uomid || !row.UomName) {
                    showRowError(t('UOM is missing for item ', 'الوحدة غير موجودة للصنف ') + row.ProductNo + '.', $('#DamageVoucherTable tbody tr').eq(i).find('.uom-name'));
                    return false;
                }
                if (row.Qty <= 0) {
                    showRowError(t('Qty must be greater than zero for item ', 'يجب أن تكون الكمية أكبر من صفر للصنف ') + row.ProductNo + '.', $('#DamageVoucherTable tbody tr').eq(i).find('.qty'));
                    return false;
                }
                if (row.Qty > row.Balance) {
                    showRowError(t('Qty cannot be greater than balance for item ', 'لا يمكن أن تكون الكمية أكبر من الرصيد للصنف ') + row.ProductNo + '. ' + t('Balance: ', 'الرصيد: ') + money(row.Balance), $('#DamageVoucherTable tbody tr').eq(i).find('.qty'));
                    return false;
                }
                var stockKey = (row.Barcode + '|' + row.Uomid).toLowerCase();
                if (stockKeys[stockKey]) {
                    showRowError(t('Duplicate Barcode/UOM stock line is not allowed: ', 'لا يسمح بتكرار الباركود/الوحدة في حركة المخزون: ') + row.Barcode + '.', $('#DamageVoucherTable tbody tr').eq(i).find('.item-code'));
                    return false;
                }
                stockKeys[stockKey] = true;
            }
            return true;
        }

        function saveVoucher() {
            recalcAll();
            if (!validateVoucher()) return;

            var mode = currentMode();
            var payload = {
                TransType: mode === 'EDIT' ? 'Edit' : 'New',
                VoucherNo: mode === 'EDIT' ? currentEditVoucherNo() : null,
                VoucherType: 'DAMAGE',
                VoucherDate: $('#txtTransDate').val(),
                FinancialYear: $('#txtYear').val(),
                FromStoreCode: $('#txtStoreCode').val(),
                SupplierCode: $('#txtSupplierCode').val(),
                SupplierName: $('#txtSupplierName').val(),
                ReferenceNo: $('#txtReferenceNo').val(),
                ReferenceDate: $('#txtReferenceDate').val(),
                Description: $('#txtDescription').val(),
                InvoiceType: $('#ddlInvoiceType').val(),
                Remarks: $('#txtRemarks').val(),
                IsChecked: $('#chkChecked').is(':checked'),
                Items: collectRows()
            };

            $('#btnSave').prop('disabled', true);
            $.ajax({
                url: url('urlSaveDamage'),
                type: 'POST',
                data: JSON.stringify(payload),
                contentType: 'application/json; charset=utf-8'
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    $('#btnSave').prop('disabled', false);
                    showError(pick(response, 'message', 'Message'));
                    return;
                }
                var voucherNo = parseInt(pick(response, 'voucherNo', 'VoucherNo') || '0', 10);
                $('#txtTransNo').val(voucherNo);
                setMode('EDIT', 'POSTED');
                showMessage(pick(response, 'message', 'Message') || t('Damage voucher saved successfully.', 'تم حفظ سند التالف بنجاح.'));
                loadDamage(voucherNo, true);
            }).fail(function (xhr) {
                $('#btnSave').prop('disabled', false);

                showError(
                    readAjaxError(
                        xhr,
                        t('Save failed.', 'فشل الحفظ.')
                    )
                );
            });
            //}).always(function () {
            //    if ($('#hdnLoadedStatus').val() !== 'CANCELLED') $('#btnSave').prop('disabled', false);
            //});
        }

        function openDamageSearch() {
            if (!ensureStoreSelected()) return;
            $('#txtFindTransNo').val('');
            $('#tblDamageSearch tbody').empty();
            $('#DamageSearchModal').modal('show');
            searchDamage();
        }

        function searchDamage() {
            $.get(url('urlSearchDamage'), {
                transNo: $('#txtFindTransNo').val(),
                fromStoreCode: $('#txtStoreCode').val()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    showError(pick(response, 'message', 'Message'));
                    return;
                }
                var data = pick(response, 'data', 'Data') || [];
                var html = '';
                $.each(data, function (_, voucher) {
                    html += '<tr class="damage-row" data-no="' + esc(pick(voucher, 'VoucherNo', 'voucherNo')) + '">' +
                        '<td>' + esc(pick(voucher, 'VoucherNo', 'voucherNo')) + '</td><td>' + esc(formatDate(pick(voucher, 'VoucherDate', 'voucherDate'))) + '</td>' +
                        '<td>' + esc(pick(voucher, 'FromStoreCode', 'fromStoreCode')) + '</td><td>' + esc(pick(voucher, 'FromStoreName', 'fromStoreName')) + '</td>' +
                        '<td>' + esc(pick(voucher, 'SupplierName', 'supplierName')) + '</td><td>' + esc(pick(voucher, 'ReferenceNo', 'referenceNo')) + '</td>' +
                        '<td>' + esc(pick(voucher, 'Description', 'description')) + '</td><td class="text-right">' + money(pick(voucher, 'NetCost', 'netCost')) + '</td>' +
                        '<td>' + esc(pick(voucher, 'StatusText', 'statusText') || pick(voucher, 'Status', 'status')) + '</td></tr>';
                });
                if (!html) html = '<tr><td colspan="9" class="text-center">' + esc(t('No damage voucher found.', 'لم يتم العثور على سند تالف.')) + '</td></tr>';
                $('#tblDamageSearch tbody').html(html);
            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Unable to search damage vouchers.', 'تعذر البحث عن سندات التالف.')));
            });
        }

        function loadDamage(voucherNo, keepMessage) {
            $.get(url('urlGetDamage'), {
                transNo: voucherNo,
                fromStoreCode: $('#txtStoreCode').val()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    showError(pick(response, 'message', 'Message'));
                    return;
                }
                var voucher = pick(response, 'data', 'Data');
                var storeCode = $.trim(pick(voucher, 'FromStoreCode', 'fromStoreCode'));
                $('#txtTransNo').val(pick(voucher, 'VoucherNo', 'voucherNo'));
                $('#txtTransDate').val(formatDate(pick(voucher, 'VoucherDate', 'voucherDate')));
                $('#txtYear').val(pick(voucher, 'FinancialYear', 'financialYear') || $('#hdnFinancialYear').val());
                $('#txtStoreCode').val(storeCode).data('resolved-store-code', storeCode);
                $('#txtStoreName').val(pick(voucher, 'FromStoreName', 'fromStoreName'));
                var loadedSupplierCode = $.trim(pick(voucher, 'SupplierCode', 'supplierCode'));
                $('#txtSupplierCode').val(loadedSupplierCode).data('resolved-supplier-code', loadedSupplierCode);
                $('#txtSupplierName').val(pick(voucher, 'SupplierName', 'supplierName'));
                $('#txtItemSupplier').val(loadedSupplierCode);
                $('#txtReferenceNo').val(pick(voucher, 'ReferenceNo', 'referenceNo'));
                $('#txtReferenceDate').val(formatDate(pick(voucher, 'ReferenceDate', 'referenceDate')));
                $('#txtDescription').val(pick(voucher, 'Description', 'description'));
                $('#ddlInvoiceType').val(pick(voucher, 'InvoiceType', 'invoiceType') || 'Credit');
                $('#txtRemarks').val(pick(voucher, 'Remarks', 'remarks'));
                $('#chkChecked').prop('checked', pick(voucher, 'IsChecked', 'isChecked') === true);
                $('#txtNetCost,#txtGrandTotalCost').val(money(pick(voucher, 'NetCost', 'netCost')));
                $('#txtNetSale,#txtGrandTotalSale').val(money(pick(voucher, 'NetSale', 'netSale')));

                $('#DamageVoucherTable tbody').empty();
                var items = pick(voucher, 'Items', 'items') || [];
                $.each(items, function (_, line) {
                    addRow({
                        ProductNo: pick(line, 'ProductNo', 'productNo'), Barcode: pick(line, 'Barcode', 'barcode'), ItemName: pick(line, 'ItemName', 'itemName'),
                        Uomid: pick(line, 'Uomid', 'uomid'), UomName: pick(line, 'UomName', 'uomName'), Qty: pick(line, 'Qty', 'qty'), Packing: pick(line, 'Packing', 'packing'),
                        UnitCost: pick(line, 'UnitCost', 'unitCost'), UnitPrice: pick(line, 'UnitPrice', 'unitPrice'), SupplierCode: pick(line, 'SupplierCode', 'supplierCode'),
                        SupplierName: pick(line, 'SupplierName', 'supplierName'), Balance: pick(line, 'Balance', 'balance')
                    });
                });
                while ($('#DamageVoucherTable tbody tr').length < MIN_GRID_ROWS) addRow();

                var status = (pick(voucher, 'Status', 'status') || '').toString().toUpperCase();
                setMode('EDIT', status);
                recalcAll();
                refreshAllBalances();
                $('#DamageSearchModal').modal('hide');
                if (keepMessage) {
                    $('#btnSave').prop('disabled', true);
                } else {
                    clearMessages();
                }
            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Unable to load damage voucher.', 'تعذر تحميل سند التالف.')));
            });
        }

        function deleteVoucher() {
            if (currentMode() !== 'EDIT') {
                showError(t('Open a saved damage voucher first.', 'افتح سند تالف محفوظاً أولاً.'));
                return;
            }
            if (($('#hdnLoadedStatus').val() || '').toUpperCase() === 'CANCELLED') {
                showError(t('Voucher is already cancelled.', 'السند ملغي بالفعل.'));
                return;
            }
            var voucherNo = currentEditVoucherNo();
            if (!voucherNo) {
                showError(t('Transaction No is required.', 'رقم الحركة مطلوب.'));
                return;
            }
            if (!window.confirm(t('Cancel this damage voucher and restore stock?', 'هل تريد إلغاء سند التالف وإرجاع المخزون؟'))) return;

            $.ajax({
                url: url('urlDeleteDamage'),
                type: 'POST',
                data: JSON.stringify({
                    VoucherNo: voucherNo,
                    FromStoreCode: $('#txtStoreCode').val(),
                    Remarks: $.trim($('#txtRemarks').val()) || t('Cancelled from Damage Voucher screen', 'تم الإلغاء من شاشة سند التالف')
                }),
                contentType: 'application/json; charset=utf-8'
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    showError(pick(response, 'message', 'Message'));
                    return;
                }
                setMode('EDIT', 'CANCELLED');
                showMessage(pick(response, 'message', 'Message') || t('Damage voucher cancelled and stock restored.', 'تم إلغاء سند التالف وإرجاع المخزون.'));
                refreshAllBalances();
            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Cancel failed.', 'فشل الإلغاء.')));
            });
        }

        function printVoucher() {
            var voucherNo = currentEditVoucherNo();
            if (currentMode() !== 'EDIT' || !voucherNo) {
                showError(t('Save or open a damage voucher before printing.', 'احفظ أو افتح سند تالف قبل الطباعة.'));
                return;
            }
            var printUrl = url('urlPrintDamage') + '?transNo=' + encodeURIComponent(voucherNo) + '&fromStoreCode=' + encodeURIComponent($('#txtStoreCode').val());
            window.open(printUrl, '_blank');
        }

        function deleteSelectedRow() {
            if ($('#hdnLoadedStatus').val() === 'CANCELLED') return;
            if (!selectedRow || !selectedRow.length) {
                showError(t('Please select row first.', 'يرجى اختيار صف أولاً.'));
                return;
            }
            selectedRow.remove();
            selectedRow = null;
            while ($('#DamageVoucherTable tbody tr').length < MIN_GRID_ROWS) addRow();
            renumberRows();
            recalcAll();
        }

        function normalizeScreenDateText(value) {
            value = $.trim(value || '').replace(/[\/.]/g, '-');
            if (!value) return '';

            var iso = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(value);
            if (iso) return pad(parseInt(iso[3], 10)) + '-' + pad(parseInt(iso[2], 10)) + '-' + iso[1];

            var normal = /^(\d{1,2})-(\d{1,2})-(\d{4})$/.exec(value);
            if (normal) return pad(parseInt(normal[1], 10)) + '-' + pad(parseInt(normal[2], 10)) + '-' + normal[3];

            return value;
        }

        function parseScreenDate(value) {
            var match = /^(\d{2})-(\d{2})-(\d{4})$/.exec($.trim(value || ''));
            if (!match) return null;
            var day = parseInt(match[1], 10);
            var month = parseInt(match[2], 10);
            var year = parseInt(match[3], 10);
            var date = new Date(year, month - 1, day);
            if (date.getFullYear() !== year || date.getMonth() !== month - 1 || date.getDate() !== day) return null;
            return date;
        }

        function validateDateField(fieldId, required) {
            var $field = $('#' + fieldId);
            var value = normalizeScreenDateText($field.val());
            $field.val(value);
            if (!value && !required) {
                $field.removeClass('tv-error');
                $('.tv-field-error[data-for="' + fieldId + '"]').empty();
                return true;
            }
            if (!value && required) {
                showError(t('Transaction Date is required.', 'تاريخ الحركة مطلوب.'), fieldId);
                return false;
            }
            var parsed = parseScreenDate(value);
            if (!parsed) {
                showError(t('Enter a valid date in DD-MM-YYYY format.', 'أدخل تاريخاً صحيحاً بصيغة يوم-شهر-سنة.'), fieldId);
                return false;
            }
            var todayDate = new Date();
            todayDate.setHours(0, 0, 0, 0);
            if (parsed > todayDate) {
                showError(t('Future date is not allowed.', 'لا يسمح بتاريخ مستقبلي.'), fieldId);
                return false;
            }

            $field.removeClass('tv-error');
            $('.tv-field-error[data-for="' + fieldId + '"]').empty();
            return true;
        }

        function focusFirstItem() {
            focusField($('#DamageVoucherTable tbody tr:first .item-code'));
        }

        function moveQtyToNextRow($qty) {
            var $row = $qty.closest('tr');
            var $next = $row.next('tr').find('.item-code');
            if (!$next.length) {
                addRow();
                $next = $('#DamageVoucherTable tbody tr:last .item-code');
            }
            focusField($next);
        }

        function bindEvents() {
            $('#btnNew').on('click', clearVoucher);
            $('#btnSave').on('click', saveVoucher);
            $('#btnInvDelete').on('click', deleteVoucher);
            $('#btnAddRow').on('click', function () { addRow(); });
            $('#btnDeleteRow').on('click', deleteSelectedRow);
            $('#btnFind,#btnTransSearch').on('click', openDamageSearch);
            $('#btnPrint').on('click', printVoucher);
            $('#btnExit').on('click', function () { window.location.href = '/Sales/TouchPOS'; });

            $('#btnTransDatePicker').on('click', function () {
                if (!$(this).prop('disabled') && $.fn.datepicker) $('#txtTransDate').datepicker('show');
                else focusField('#txtTransDate');
            });
            $('#btnReferenceDatePicker').on('click', function () {
                if (!$(this).prop('disabled') && $.fn.datepicker) $('#txtReferenceDate').datepicker('show');
                else focusField('#txtReferenceDate');
            });

            $('#btnStoreSearch').on('click', openStoreModal);
            $('#btnStoreModalSearch').on('click', searchStores);
            $('#txtStoreSearchCode,#txtStoreSearchName').on('keydown', function (event) {
                if (event.key === 'Enter') { event.preventDefault(); searchStores(); }
            });
            $('#txtStoreCode').on('keydown', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();
                    resolveStoreByCode(this.value, true);
                }
            });
            $('#txtStoreCode').on('blur', function () {
                var typedCode = $.trim(this.value);
                var resolvedCode = $.trim($(this).data('resolved-store-code') || '');
                if (!sameCode(typedCode, resolvedCode)) resolveStoreByCode(typedCode, false);
            });
            $('#txtStoreCode').on('input', function () {
                handleStoreCodeInput(this.value);
            });

            $('#btnSupplierSearch').on('click', openSupplierModal);
            $('#btnSupplierModalSearch').on('click', function () { searchSuppliers(true); });
            $('#btnSupplierSelect').on('click', selectCurrentSupplierRow);

            $('#txtSupplierSearchCode,#txtSupplierSearchName').on('keydown', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();

                    var $selected = $('#tblSupplierSearch tbody .supplier-row.modal-selected-row:first');
                    var currentCode = $.trim($('#txtSupplierSearchCode').val());
                    var selectedCode = $.trim(($selected.data('code') || '').toString());

                    if ($selected.length && currentCode && selectedCode.toLowerCase() === currentCode.toLowerCase()) {
                        selectCurrentSupplierRow();
                    } else {
                        searchSuppliers(true);
                    }
                }
            });

            $('#tblStoreSearch').on('keydown', '.store-row', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();
                    setStore($(this).data('code'), $(this).data('name'));
                }
            });

            $('#tblSupplierSearch').on('keydown', '.supplier-row', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();
                    $(this).addClass('modal-selected-row').siblings().removeClass('modal-selected-row');
                    selectCurrentSupplierRow();
                }
            });

            $('#txtSupplierCode').on('input', function () {
                var typedCode = $.trim(this.value);
                var resolvedCode = $.trim($(this).data('resolved-supplier-code') || '');

                if (!sameCode(typedCode, resolvedCode)) {
                    if (resolvedCode && hasSelectedItems()) resetGridRows();
                    $('#txtSupplierName,#txtItemSupplier').val('');
                    $(this).data('resolved-supplier-code', '');
                    $('#SupplierModal').data('current-supplier-code', '');
                }
            });

            $('#txtSupplierCode').on('keydown', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();
                    resolveSupplierByCode(this.value, true);
                }
            });

            $('#txtSupplierCode').on('blur', function () {
                var code = $.trim(this.value);
                if ($(this).data('resolving')) return;
                if (code && !$.trim($('#txtSupplierName').val())) resolveSupplierByCode(code, false);
            });

            $('#txtTransDate').on('keydown', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();
                    if (validateDateField('txtTransDate', true)) focusField('#txtSupplierCode');
                }
            }).on('change blur', function () {
                if ($.trim(this.value)) validateDateField('txtTransDate', true);
            });

            $('#txtReferenceNo').on('keydown', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();
                    focusField('#txtReferenceDate');
                }
            });
            $('#txtReferenceDate').on('keydown', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();
                    if (validateDateField('txtReferenceDate', false)) focusField('#txtDescription');
                }
            }).on('change blur', function () {
                validateDateField('txtReferenceDate', false);
            });
            $('#txtDescription').on('keydown', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();
                    focusField('#ddlInvoiceType', false);
                }
            });
            $('#ddlInvoiceType').on('keydown change', function (event) {
                if (event.type === 'change' || event.key === 'Enter' || event.which === 13) {
                    if (event.type === 'keydown') event.preventDefault();
                    focusFirstItem();
                }
            });

            $('#btnItemModalSearch').on('click', searchItems);
            $('#txtItemSearchTerm,#txtItemSupplier,#txtItemCost,#txtItemSale').on('keydown', function (event) {
                if (event.key === 'Enter') { event.preventDefault(); searchItems(); }
            });

            $('#btnFindDamageSearch').on('click', searchDamage);
            $('#txtFindTransNo').on('keydown', function (event) {
                if (event.key === 'Enter') { event.preventDefault(); searchDamage(); }
            });

            $(document).on('click', '#DamageVoucherTable tbody tr', function () {
                $('#DamageVoucherTable tbody tr').removeClass('selected-row');
                selectedRow = $(this).addClass('selected-row');
            });
            $(document).on('click', '.btn-row-item', function () { openItemModal($(this).closest('tr')); });
            $(document).on('click', '.btn-row-uom', function () { openUomModal($(this).closest('tr')); });
            $(document).on('keydown', '.item-code', function (event) {
                if (event.key === 'Enter') { event.preventDefault(); resolveTypedItem($(this).closest('tr')); }
            });
            $(document).on('blur', '.item-code', function () { resolveTypedItem($(this).closest('tr')); });
            $(document).on('input', '.item-code', function () {
                var $row = $(this).closest('tr');
                if ($.trim($(this).val()) !== $.trim($row.find('.product-no').val())) $row.removeData('resolved-code');
            });

            $(document).on('keypress', '.qty', function (event) {
                var charCode = event.which || event.keyCode;
                var value = $(this).val() || '';
                if (charCode === 8 || charCode === 0) return true;
                if (charCode === 46) return value.indexOf('.') === -1;
                if (charCode < 48 || charCode > 57) { event.preventDefault(); return false; }
                return true;
            });
            $(document).on('input', '.qty', function () { recalcAll(); });
            $(document).on('blur', '.qty', function () { $(this).val(money($(this).val())); recalcAll(); });
            $(document).on('keydown', '.qty', function (event) {
                if (event.key === 'Enter' || event.which === 13) {
                    event.preventDefault();

                    var $qty = $(this);
                    var $row = $qty.closest('tr');
                    var productNo = $.trim($row.find('.product-no').val());
                    var qty = num($qty.val());
                    var balance = num($row.find('.balance').val());

                    $qty.val(money(qty));
                    recalcAll();

                    if (!productNo) {
                        showRowError(t('Select a valid item first.', 'اختر صنفاً صحيحاً أولاً.'), $row.find('.item-code'));
                        return;
                    }
                    if (qty <= 0) {
                        showRowError(t('Qty must be greater than zero.', 'يجب أن تكون الكمية أكبر من صفر.'), $qty);
                        return;
                    }
                    if (qty > balance) {
                        showRowError(t('Qty cannot be greater than balance. Balance: ', 'لا يمكن أن تكون الكمية أكبر من الرصيد. الرصيد: ') + money(balance), $qty);
                        return;
                    }

                    moveQtyToNextRow($qty);
                }
            });

            $(document).on('click', '.store-row,.supplier-row,.item-row,.uom-row,.damage-row', function () {
                $(this).siblings().removeClass('modal-selected-row');
                $(this).addClass('modal-selected-row');
            });
            $(document).on('dblclick', '.store-row', function () { setStore($(this).data('code'), $(this).data('name')); });
            $(document).on('dblclick', '.supplier-row', function () { setSupplier($(this).data('code'), $(this).data('name')); });
            $(document).on('dblclick', '.item-row', function () { selectDataRow($(this), '#ItemModal'); });
            $(document).on('dblclick', '.uom-row', function () { selectDataRow($(this), '#UomModal'); });
            $(document).on('dblclick', '.damage-row', function () { loadDamage(parseInt($(this).data('no') || '0', 10), false); });

            $('.required-field,#txtReferenceDate').on('input', function () {
                $(this).removeClass('tv-error');
                $('.tv-field-error[data-for="' + this.id + '"]').empty();
            });
        }

        $(document).ready(function () {
            bindEvents();
            if ($.fn.datepicker && $.datepicker) {
                $('#txtTransDate,#txtReferenceDate').datepicker('destroy');

                var purchaseCalendarOptions = {
                    dateFormat: 'dd-mm-yy',
                    changeMonth: true,
                    changeYear: true,
                    maxDate: 0,
                    yearRange: 'c-25:c+0',
                    showOtherMonths: true,
                    selectOtherMonths: false,
                    showButtonPanel: false,
                    isRTL: isArabic()
                };

                $('#txtTransDate').datepicker($.extend({}, purchaseCalendarOptions, {
                    onSelect: function () {
                        if (validateDateField('txtTransDate', true)) focusField('#txtSupplierCode');
                    }
                }));

                $('#txtReferenceDate').datepicker($.extend({}, purchaseCalendarOptions, {
                    onSelect: function () {
                        if (validateDateField('txtReferenceDate', false)) focusField('#txtDescription');
                    }
                }));
            }
            clearVoucher();
        });

    })(window.jQuery);
})();
