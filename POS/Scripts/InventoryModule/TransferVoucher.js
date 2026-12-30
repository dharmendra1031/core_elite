(function bootTransferVoucher() {
    if (!window.jQuery) {
        window.setTimeout(bootTransferVoucher, 50);
        return;
    }

    (function ($) {
        'use strict';

        var selectedRow = null;
        var storeTarget = '';
        var language = (($('#hdnLanguage').val() || 'en') + '').toLowerCase();
        var isAdmin = (($('#hdnIsAdmin').val() || 'false') + '').toLowerCase() === 'true';
        var nextNoRequest = null;
        var storeResolveRequests = { FROM: null, TO: null };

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

        function focusControl(field, delay) {
            var $field = field && field.jquery ? field : (field ? $('#' + field) : $());
            if (!$field.length) return;

            window.setTimeout(function () {
                if ($field.prop('disabled') || !$field.is(':visible')) return;
                $field.trigger('focus');
                if ($field.is('input[type="text"], input:not([type]), textarea')) {
                    try { $field.select(); } catch (ignore) { }
                }
            }, delay || 120);
        }

        function sameStoreCode(left, right) {
            return $.trim(left || '').toLowerCase() === $.trim(right || '').toLowerCase();
        }

        function abortRequest(request) {
            if (request && request.readyState !== 4) request.abort();
        }

        function showError(message, field) {
            message = message || t('Something went wrong.', 'حدث خطأ.');
            $('#tvPageMessage').removeClass('success info').addClass('error').text(message).show();

            var $field = field && field.jquery ? field : (field ? $('#' + field) : $());
            if ($field.length) {
                $field.addClass('tv-error');
                var fieldId = $field.attr('id');
                if (fieldId) $('.tv-field-error[data-for="' + fieldId + '"]').text(message);
                focusControl($field, 150);
            }

            if (window.toastr) toastr.error(message);
        }

        function showMessage(message) {
            message = message || t('Done.', 'تم.');
            $('#tvPageMessage').removeClass('error info').addClass('success').text(message).show();
            if (window.toastr) toastr.success(message);
        }

        function clearMessages() {
            $('#tvPageMessage')
                .removeClass('error success info')
                .empty()
                .hide();

            $('.tv-error').removeClass('tv-error');
            $('.tv-field-error').empty();

            // Modal warning bhi clear honge
            $('#itemStoreWarning,#uomItemWarning').hide();

            // Purana toastr message bhi remove
            if (window.toastr) {
                toastr.clear();
            }
        }

        function setMode(mode, status) {
            mode = (mode || 'NEW').toUpperCase();
            status = (status || '').toUpperCase();

            $('#hdnTransType').val(mode === 'EDIT' ? 'Edit' : 'New');
            $('#hdnLoadedStatus').val(status);
            $('#txtStatus').val(status);
            $('#btnSaveText').text(mode === 'EDIT' ? t('Update', 'تحديث') : t('Save', 'حفظ'));

            var isCancelled = status === 'CANCELLED';
            var lockStores = mode === 'EDIT' || isCancelled;

            $('#txtFromStoreCode').prop('readonly', !isAdmin || lockStores);
            $('#btnFromStoreSearch').prop('disabled', !isAdmin || lockStores);
            $('#txtToStoreCode').prop('readonly', lockStores);
            $('#btnToStoreSearch').prop('disabled', lockStores);

            $('#btnSave').prop('disabled', isCancelled);
            $('#btnInvDelete').prop('disabled', mode !== 'EDIT' || isCancelled);
            $('#btnAddRow,#btnDeleteRow').prop('disabled', isCancelled);
            $('#txtTransDate,#btnTransDatePicker,#txtRemarks,#chkChecked').prop('disabled', isCancelled);
            $('#TransferVoucherTable input').prop('disabled', isCancelled);
        }

        function rowTemplate(data) {
            data = data || {};

            return '' +
                '<tr>' +
                '<td class="ln text-center"></td>' +
                '<td>' +
                '<div class="tv-cell-group">' +
                '<input type="text" class="form-control input-sm item-code" maxlength="20" autocomplete="off" value="' + esc(pick(data, 'ProductNo', 'productNo')) + '" />' +
                '<button type="button" class="btn-row-item" title="' + t('Search Item', 'بحث صنف') + '"><span class="tv-search-icon">&#128269;</span></button>' +
                '</div>' +
                '<input type="hidden" class="product-no" value="' + esc(pick(data, 'ProductNo', 'productNo')) + '" />' +
                '<input type="hidden" class="barcode" value="' + esc(pick(data, 'Barcode', 'barcode')) + '" />' +
                '</td>' +
                '<td><input type="text" class="form-control input-sm item-name readonly-blue" readonly value="' + esc(pick(data, 'ItemName', 'itemName')) + '" /></td>' +
                '<td>' +
                '<div class="tv-cell-group">' +
                '<input type="text" class="form-control input-sm uom-name readonly-blue" readonly value="' + esc(pick(data, 'UomName', 'uomName')) + '" />' +
                '<button type="button" class="btn-row-uom" title="' + t('UOM Details', 'تفاصيل الوحدة') + '"><span class="tv-search-icon">&#128269;</span></button>' +
                '</div>' +
                '<input type="hidden" class="uomid" value="' + esc(pick(data, 'Uomid', 'uomid') || 0) + '" />' +
                '</td>' +
                '<td><input type="text" class="form-control input-sm text-right qty" maxlength="12" inputmode="decimal" autocomplete="off" value="' + money(pick(data, 'Qty', 'qty')) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right packing readonly-blue" readonly value="' + money(pick(data, 'Packing', 'packing') || 1) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right unit-cost readonly-blue" readonly value="' + money(pick(data, 'UnitCost', 'unitCost')) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm text-right unit-price readonly-blue" readonly value="' + money(pick(data, 'UnitPrice', 'unitPrice')) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm supp-code readonly-blue" readonly value="' + esc(pick(data, 'SupplierCode', 'supplierCode')) + '" /></td>' +
                '<td><input type="text" class="form-control input-sm supp-name readonly-blue" readonly value="' + esc(pick(data, 'SupplierName', 'supplierName')) + '" /></td>' +
                '<td>' +
                '<input type="text" class="form-control input-sm text-right total-price readonly-blue" readonly value="0.000" />' +
                '<input type="hidden" class="total-cost" value="0.000" />' +
                '<input type="hidden" class="total-sale" value="0.000" />' +
                '<input type="hidden" class="balance" value="' + money(pick(data, 'Balance', 'balance')) + '" />' +
                '</td>' +
                '</tr>';
        }

        function addRow(data) {
            $('#TransferVoucherTable tbody').append(rowTemplate(data));
            renumberRows();
            recalcAll();
        }

        function renumberRows() {
            $('#TransferVoucherTable tbody tr').each(function (index) {
                $(this).find('.ln').text(index + 1);
            });
        }

        function clearRow($row, keepTypedCode) {
            var typedCode = keepTypedCode ? $.trim($row.find('.item-code').val()) : '';

            $row.find('.product-no,.barcode,.item-name,.uom-name,.supp-code,.supp-name').val('');
            $row.find('.uomid').val('0');
            $row.find('.qty,.unit-cost,.unit-price,.total-price,.total-cost,.total-sale,.balance').val('0.000');
            $row.find('.packing').val('1.000');
            $row.find('.item-code').val(typedCode);
            $row.removeData('resolved-code');
            recalcAll();
        }

        function clearAllItemRows() {
            $('#TransferVoucherTable tbody tr').each(function () {
                clearRow($(this), false);
            });
        }

        function recalcRow($row) {
            var qty = num($row.find('.qty').val());
            var cost = num($row.find('.unit-cost').val());
            var price = num($row.find('.unit-price').val());

            var totalCost = qty * cost;
            var totalSale = qty * price;

            $row.find('.total-cost').val(money(totalCost));
            $row.find('.total-sale').val(money(totalSale));
            $row.find('.total-price').val(money(totalSale));

            var balance = num($row.find('.balance').val());
            $row.find('.qty').toggleClass('tv-error', qty > 0 && qty > balance);
        }

        function recalcAll() {
            var totalCost = 0;
            var totalSale = 0;

            $('#TransferVoucherTable tbody tr').each(function () {
                var $row = $(this);
                recalcRow($row);
                totalCost += num($row.find('.total-cost').val());
                totalSale += num($row.find('.total-sale').val());
            });

            $('#txtNetCost,#txtGrandTotalCost').val(money(totalCost));
            $('#txtNetSale,#txtGrandTotalSale').val(money(totalSale));
        }

        function clearVoucher() {
            clearMessages();
            selectedRow = null;

            setMode('NEW', '');

            $('#txtYear').val($('#hdnFinancialYear').val());
            $('#txtTransDate').val($('#hdnToday').val());
            $('#txtTransNo').val('');
            $('#txtRemarks').val('');
            $('#chkChecked').prop('checked', false);
            $('#txtNetCost,#txtGrandTotalCost,#txtNetSale,#txtGrandTotalSale').val('0.000');

            if (isAdmin) {
                $('#txtFromStoreCode,#txtFromStoreName').val('');
                $('#txtFromStoreCode').data('resolved-store-code', '');
                $('#txtToStoreCode,#txtToStoreName').val('');
                $('#txtToStoreCode').data('resolved-store-code', '');
            } else {
                var loginStoreCode = $.trim($('#hdnLoginStoreCode').val());
                $('#txtFromStoreCode').val(loginStoreCode);
                $('#txtFromStoreName').val($.trim($('#hdnLoginStoreName').val()));
                $('#txtFromStoreCode').data('resolved-store-code', loginStoreCode);
                $('#txtToStoreCode,#txtToStoreName').val('');
                $('#txtToStoreCode').data('resolved-store-code', '');
            }

            $('#TransferVoucherTable tbody').empty();
            for (var i = 0; i < 5; i++) addRow();

            if (!isAdmin) getNextNo();

            focusControl(isAdmin ? 'txtFromStoreCode' : 'txtToStoreCode', 180);
        }

        function getNextNo() {
            var fromStore = $.trim($('#txtFromStoreCode').val());

            if (currentMode() !== 'NEW' || !fromStore || !$.trim($('#txtFromStoreName').val())) {
                if (currentMode() === 'NEW') $('#txtTransNo').val('');
                return;
            }

            if (nextNoRequest && nextNoRequest.readyState !== 4) nextNoRequest.abort();

            nextNoRequest = $.get(url('urlNextTransferNo'), { fromStoreCode: fromStore })
                .done(function (response) {
                    if (pick(response, 'success', 'Success') === true) {
                        if (sameStoreCode($('#txtFromStoreCode').val(), fromStore) && currentMode() === 'NEW') {
                            $('#txtTransNo').val(pick(response, 'voucherNo', 'VoucherNo'));
                        }
                    } else {
                        $('#txtTransNo').val('');
                        showError(pick(response, 'message', 'Message'), 'txtFromStoreCode');
                    }
                })
                .fail(function (xhr, status) {
                    if (status === 'abort') return;
                    $('#txtTransNo').val('');
                    showError(readAjaxError(xhr, t('Unable to get next store transaction number.', 'تعذر الحصول على رقم التحويل التالي للمخزن.')), 'txtFromStoreCode');
                });
        }





        function readAjaxError(xhr, fallback) {
            if (xhr && xhr.responseJSON && xhr.responseJSON.message) return xhr.responseJSON.message;
            if (xhr && xhr.responseText) return xhr.responseText;
            return fallback;
        }

        function validateStoreDifference(changedFieldId) {
            var fromStore = $.trim($('#txtFromStoreCode').val());
            var toStore = $.trim($('#txtToStoreCode').val());

            if (fromStore && toStore && sameStoreCode(fromStore, toStore)) {
                var message = t('From Store and To Store cannot be same.', 'لا يمكن أن يكون المخزنان نفس المخزن.');

                if (changedFieldId === 'txtFromStoreCode') {
                    $('#txtFromStoreCode,#txtFromStoreName').val('');
                    $('#txtFromStoreCode').data('resolved-store-code', '');
                    $('#txtTransNo').val('');
                    clearAllItemRows();
                } else {
                    $('#txtToStoreCode,#txtToStoreName').val('');
                    $('#txtToStoreCode').data('resolved-store-code', '');
                }

                showError(message, changedFieldId || 'txtToStoreCode');
                return false;
            }

            return true;
        }

        function focusAfterStore(target) {
            var $next = target === 'FROM' ? $('#txtToStoreCode') : $('#txtTransDate');
            var $modal = $('#StoreModal');
            var modalIsOpen = $modal.hasClass('show') || $modal.hasClass('in');

            if (modalIsOpen) {
                $modal.one('hidden.bs.modal', function () { focusControl($next, 50); });
            } else {
                focusControl($next, 120);
            }
        }


        function handleStoreCodeInput(target, value) {
            if (currentMode() === 'EDIT') return;

            var $code = target === 'FROM' ? $('#txtFromStoreCode') : $('#txtToStoreCode');
            var $name = target === 'FROM' ? $('#txtFromStoreName') : $('#txtToStoreName');
            var enteredCode = $.trim(value || '');
            var resolvedCode = $.trim($code.data('resolved-store-code') || '');

            $code.removeClass('tv-error');
            $('.tv-field-error[data-for="' + $code.attr('id') + '"]').empty();

            if (!enteredCode) {
                abortRequest(storeResolveRequests[target]);
                $name.val('');
                $code.data('resolved-store-code', '');

                if (target === 'FROM') {
                    abortRequest(nextNoRequest);
                    $('#txtTransNo').val('');
                    if (resolvedCode) clearAllItemRows();
                }
                return;
            }

            if (resolvedCode && !sameStoreCode(enteredCode, resolvedCode)) {
                $name.val('');
                $code.data('resolved-store-code', '');

                if (target === 'FROM') {
                    abortRequest(nextNoRequest);
                    $('#txtTransNo').val('');
                    clearAllItemRows();
                }
            }
        }

        function openStoreModal(target) {
            if (currentMode() === 'EDIT') return;
            if (target === 'FROM' && !isAdmin) return;

            storeTarget = target;
            $('#hdnStoreTarget').val(target);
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
                    html += '<tr class="store-row" data-code="' + esc(pick(store, 'StoreCode', 'storeCode')) + '" data-name="' + esc(pick(store, 'StoreName', 'storeName')) + '">' +
                        '<td>' + esc(pick(store, 'StoreCode', 'storeCode')) + '</td>' +
                        '<td>' + esc(pick(store, 'StoreName', 'storeName')) + '</td>' +
                        '</tr>';
                });

                $('#tblStoreSearch tbody').html(html);
            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Unable to load stores.', 'تعذر تحميل المخازن.')));
            });
        }

        function setStore(code, name) {
            clearMessages();
            code = $.trim(code || '');
            name = $.trim(name || '');

            if (!code || !name) return;

            if (storeTarget === 'FROM') {
                var previousResolvedCode = $.trim($('#txtFromStoreCode').data('resolved-store-code') || '');

                $('#txtFromStoreCode').val(code);
                $('#txtFromStoreName').val(name);

                if (!validateStoreDifference('txtFromStoreCode')) {
                    $('#StoreModal').one('hidden.bs.modal', function () {
                        focusControl('txtFromStoreCode', 50);
                    }).modal('hide');
                    return;
                }

                $('#txtFromStoreCode').data('resolved-store-code', code);

                if (!sameStoreCode(previousResolvedCode, code)) {
                    clearAllItemRows();
                }

                getNextNo();
                focusAfterStore('FROM');
            } else {
                $('#txtToStoreCode').val(code);
                $('#txtToStoreName').val(name);
                $('#txtToStoreCode').data('resolved-store-code', code);

                if (!validateStoreDifference('txtToStoreCode')) {
                    $('#StoreModal').one('hidden.bs.modal', function () {
                        focusControl('txtToStoreCode', 50);
                    }).modal('hide');
                    return;
                }

                focusAfterStore('TO');
            }

            $('#StoreModal').modal('hide');
        }


        function resolveStoreByCode(target, code) {
            if (currentMode() === 'EDIT') return;
            if (target === 'FROM' && !isAdmin) return;

            code = $.trim(code || '');
            var fieldId = target === 'FROM' ? 'txtFromStoreCode' : 'txtToStoreCode';
            var $code = $('#' + fieldId);
            var $name = target === 'FROM' ? $('#txtFromStoreName') : $('#txtToStoreName');

            if (!code) {
                $name.val('');
                if (target === 'FROM') {
                    var oldResolvedCode = $.trim($code.data('resolved-store-code') || '');
                    $code.data('resolved-store-code', '');
                    $('#txtTransNo').val('');
                    if (oldResolvedCode) clearAllItemRows();
                } else {
                    $code.data('resolved-store-code', '');
                }
                return;
            }

            if (target === 'FROM') {
                var alreadyResolved = $.trim($code.data('resolved-store-code') || '');
                if (sameStoreCode(alreadyResolved, code) && $.trim($name.val())) {
                    getNextNo();
                    focusAfterStore('FROM');
                    return;
                }
            } else if ($.trim($name.val()) && sameStoreCode($code.data('resolved-store-code'), code)) {
                focusAfterStore('TO');
                return;
            }

            if (storeResolveRequests[target] && storeResolveRequests[target].readyState !== 4) {
                storeResolveRequests[target].abort();
            }

            storeResolveRequests[target] = $.get(url('urlSearchStores'), { code: code, name: '' })
                .done(function (response) {
                    if (pick(response, 'success', 'Success') !== true) {
                        $code.val('');
                        $name.val('');
                        if (target === 'FROM') {
                            $code.data('resolved-store-code', '');
                            $('#txtTransNo').val('');
                            clearAllItemRows();
                        } else {
                            $code.data('resolved-store-code', '');
                        }
                        showError(pick(response, 'message', 'Message'), fieldId);
                        return;
                    }

                    var data = pick(response, 'data', 'Data') || [];
                    var exact = null;

                    $.each(data, function (_, store) {
                        if (sameStoreCode(pick(store, 'StoreCode', 'storeCode') + '', code)) {
                            exact = store;
                            return false;
                        }
                    });

                    if (!exact) {
                        $code.val('');
                        $name.val('');
                        if (target === 'FROM') {
                            $code.data('resolved-store-code', '');
                            clearAllItemRows();
                            $('#txtTransNo').val('');
                        } else {
                            $code.data('resolved-store-code', '');
                        }
                        showError(t('Store not found.', 'المخزن غير موجود.'), fieldId);
                        return;
                    }

                    storeTarget = target;
                    setStore(pick(exact, 'StoreCode', 'storeCode'), pick(exact, 'StoreName', 'storeName'));
                })
                .fail(function (xhr, status) {
                    if (status === 'abort') return;
                    $name.val('');
                    if (target === 'FROM') {
                        $code.data('resolved-store-code', '');
                        $('#txtTransNo').val('');
                    } else {
                        $code.data('resolved-store-code', '');
                    }
                    showError(readAjaxError(xhr, t('Unable to validate store.', 'تعذر التحقق من المخزن.')), fieldId);
                });
        }


        function ensureStoresSelected() {
            var fromCode = $.trim($('#txtFromStoreCode').val());
            var fromName = $.trim($('#txtFromStoreName').val());
            var toCode = $.trim($('#txtToStoreCode').val());
            var toName = $.trim($('#txtToStoreName').val());

            if (!fromCode || !fromName) {
                showError(t('Select valid From Store first.', 'اختر مخزن التحويل منه أولاً.'), 'txtFromStoreCode');
                return false;
            }

            if (!toCode || !toName) {
                showError(t('Select valid To Store first.', 'اختر مخزن التحويل إليه أولاً.'), 'txtToStoreCode');
                return false;
            }

            if (sameStoreCode(fromCode, toCode)) {
                showError(t('From Store and To Store cannot be same.', 'لا يمكن أن يكون المخزنان نفس المخزن.'), 'txtToStoreCode');
                return false;
            }

            return true;
        }

        function getEditNoParameter() {
            return currentMode() === 'EDIT' ? currentEditVoucherNo() : 0;
        }

        function openItemModal($row) {
            if (!ensureStoresSelected()) return;
            if ($('#hdnLoadedStatus').val() === 'CANCELLED') return;

            selectedRow = $row;
            $('#txtItemSearchTerm').val($.trim($row.find('.item-code').val()));
            $('#tblItemSearch tbody').empty();
            searchItems();
            $('#ItemModal').modal('show');
            window.setTimeout(function () { $('#txtItemSearchTerm').focus(); }, 250);
        }

        function searchItems() {
            if (!ensureStoresSelected()) return;

            $.get(url('urlSearchItems'), {
                term: $('#txtItemSearchTerm').val(),
                fromStoreCode: $('#txtFromStoreCode').val(),
                supplierCode: $('#txtItemSupplier').val(),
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

        function renderItemRows(data) {
            var html = '';

            if (!data.length) {
                $('#tblItemSearch tbody').html('<tr><td colspan="10" class="text-center">' + esc(t('No item found.', 'لم يتم العثور على صنف.')) + '</td></tr>');
                return;
            }

            $.each(data, function (_, item) {
                html += buildDataRow('item-row', item, true);
            });

            $('#tblItemSearch tbody').html(html);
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
                    '<td>' + esc(productNo) + '</td>' +
                    '<td>' + esc(itemName) + '</td>' +
                    '<td>' + esc(barcode) + '</td>' +
                    '<td>' + esc(uomName) + '</td>' +
                    '<td class="text-right">' + money(packing || 1) + '</td>' +
                    '<td class="text-right">' + money(unitCost) + '</td>' +
                    '<td class="text-right">' + money(unitPrice) + '</td>' +
                    '<td>' + esc(supplierCode) + '</td>' +
                    '<td>' + esc(supplierName) + '</td>' +
                    '<td class="text-right">' + money(balance) + '</td>' +
                    '</tr>';
            }

            return '<tr class="' + className + '"' + attrs + '>' +
                '<td>' + esc(barcode) + '</td>' +
                '<td>' + esc(uomName) + '</td>' +
                '<td class="text-right">' + money(packing || 1) + '</td>' +
                '<td class="text-right">' + money(unitCost) + '</td>' +
                '<td class="text-right">' + money(unitPrice) + '</td>' +
                '<td class="text-right">' + money(balance) + '</td>' +
                '</tr>';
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

            $('#TransferVoucherTable tbody tr').each(function () {
                var $row = $(this);
                if ($currentRow && $row[0] === $currentRow[0]) return;

                var existingProduct = $.trim($row.find('.product-no').val()).toLowerCase();
                var existingBarcode = $.trim($row.find('.barcode').val()).toLowerCase();
                var existingUom = parseInt($row.find('.uomid').val() || '0', 10);
                var targetProduct = $.trim(productNo).toLowerCase();
                var targetBarcode = $.trim(barcode).toLowerCase();
                var targetUom = parseInt(uomid || '0', 10);

                if ((existingProduct === targetProduct && existingBarcode === targetBarcode && existingUom === targetUom)
                    || (existingBarcode === targetBarcode && existingUom === targetUom)) {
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

            if (!productNo || !barcode || !uomid || !uomName) {
                showError(t('Invalid Product/Barcode/UOM mapping. Select the item again.', 'ربط الصنف/الباركود/الوحدة غير صحيح. اختر الصنف مرة أخرى.'), selectedRow.find('.item-code'));
                return false;
            }

            if (duplicateLineExists(productNo, barcode, uomid, selectedRow)) {

                // Blank/new row mein typed duplicate code remove
                if (!$.trim(selectedRow.find('.product-no').val())) {
                    clearRow(selectedRow, false);
                }

                // Item ya UOM modal close hoga
                $('#ItemModal,#UomModal').modal('hide');

                showError(t(
                    'This Product/Barcode/UOM is already selected.',
                    'تم اختيار هذا الصنف/الباركود/الوحدة مسبقاً.'
                ), selectedRow.find('.item-code'));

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
            selectedRow.find('.supp-code').val(data.SupplierCode || '');
            selectedRow.find('.supp-name').val(data.SupplierName || '');
            selectedRow.find('.balance').val(money(data.Balance));
            selectedRow.data('resolved-code', productNo);

            if (num(selectedRow.find('.qty').val()) <= 0) selectedRow.find('.qty').val('1.000');

            recalcRow(selectedRow);
            recalcAll();
            clearMessages();

            window.setTimeout(function () {
                if (selectedRow && selectedRow.length) {
                    selectedRow.find('.qty').focus().select();
                }
            }, 100);

            return true;
        }

        function resolveTypedItem($row) {
            if (!ensureStoresSelected()) return;
            if ($('#hdnLoadedStatus').val() === 'CANCELLED') return;

            var code = $.trim($row.find('.item-code').val());
            if (!code) {
                clearRow($row, false);
                return;
            }

            if (($row.data('resolved-code') || '').toString() === code
                && $.trim($row.find('.product-no').val())) return;

            if ($row.data('resolving') === true) return;
            $row.data('resolving', true);
            selectedRow = $row;

            $.get(url('urlResolveItem'), {
                code: code,
                fromStoreCode: $('#txtFromStoreCode').val(),
                editVoucherNo: getEditNoParameter()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    clearRow($row, true);
                    showError(pick(response, 'message', 'Message'), $row.find('.item-code'));
                    return;
                }

                var data = pick(response, 'data', 'Data') || [];
                if (!data.length) {
                    clearRow($row, true);
                    showError(t('Item Code or Barcode not found.', 'لم يتم العثور على كود الصنف أو الباركود.'), $row.find('.item-code'));
                    return;
                }

                var typedCode = $.trim(code).toLowerCase();

                var productRows = $.grep(data, function (item) {
                    return $.trim(
                        (pick(item, 'ProductNo', 'productNo') || '').toString()
                    ).toLowerCase() === typedCode;
                });

                var barcodeRows = $.grep(data, function (item) {
                    return $.trim(
                        (pick(item, 'Barcode', 'barcode') || '').toString()
                    ).toLowerCase() === typedCode;
                });

                /*
                   Item/Product Code enter hua:
                   Item Details modal open hoga,
                   chahe item ka sirf ek hi UOM ho.
                */
                if (productRows.length > 0) {

                    clearMessages();

                    $('#txtItemSearchTerm').val(code);
                    renderItemRows(productRows);

                    $('#ItemModal').modal('show');

                    window.setTimeout(function () {
                        $('#txtItemSearchTerm').focus();
                    }, 250);

                    return;
                }

                /*
                   Exact Barcode enter hua:
                   Grid mein direct bind hoga.
                */
                if (barcodeRows.length > 0) {

                    var item = barcodeRows[0];

                    bindItemToSelectedRow({
                        ProductNo: pick(item, 'ProductNo', 'productNo'),
                        Barcode: pick(item, 'Barcode', 'barcode'),
                        ItemName: pick(item, 'ItemName', 'itemName'),
                        Uomid: pick(item, 'Uomid', 'uomid'),
                        UomName: pick(item, 'UomName', 'uomName'),
                        Packing: pick(item, 'Packing', 'packing'),
                        UnitCost: pick(item, 'UnitCost', 'unitCost'),
                        UnitPrice: pick(item, 'UnitPrice', 'unitPrice'),
                        SupplierCode: pick(item, 'SupplierCode', 'supplierCode'),
                        SupplierName: pick(item, 'SupplierName', 'supplierName'),
                        Balance: pick(item, 'Balance', 'balance')
                    });

                    return;
                }

                /*
                   Fallback:
                   matching results Item Details modal mein dikhayenge.
                */
                clearMessages();

                $('#txtItemSearchTerm').val(code);
                renderItemRows(data);
                $('#ItemModal').modal('show');

                //if (data.length === 1) {
                //    bindItemToSelectedRow({
                //        ProductNo: pick(data[0], 'ProductNo', 'productNo'),
                //        Barcode: pick(data[0], 'Barcode', 'barcode'),
                //        ItemName: pick(data[0], 'ItemName', 'itemName'),
                //        Uomid: pick(data[0], 'Uomid', 'uomid'),
                //        UomName: pick(data[0], 'UomName', 'uomName'),
                //        Packing: pick(data[0], 'Packing', 'packing'),
                //        UnitCost: pick(data[0], 'UnitCost', 'unitCost'),
                //        UnitPrice: pick(data[0], 'UnitPrice', 'unitPrice'),
                //        SupplierCode: pick(data[0], 'SupplierCode', 'supplierCode'),
                //        SupplierName: pick(data[0], 'SupplierName', 'supplierName'),
                //        Balance: pick(data[0], 'Balance', 'balance')
                //    });
                //    return;
                //}

                //renderUomRows(data);
                //$('#UomModal').modal('show');
            }).fail(function (xhr) {
                clearRow($row, true);
                showError(readAjaxError(xhr, t('Unable to resolve item.', 'تعذر التحقق من الصنف.')), $row.find('.item-code'));
            }).always(function () {
                $row.data('resolving', false);
            });
        }

        function openUomModal($row) {
            if (!ensureStoresSelected()) return;
            if ($('#hdnLoadedStatus').val() === 'CANCELLED') return;

            var productNo = $.trim($row.find('.product-no').val() || $row.find('.item-code').val());
            if (!productNo) {
                showError(t('Select item first.', 'اختر الصنف أولاً.'), $row.find('.item-code'));
                return;
            }

            selectedRow = $row;

            $.get(url('urlSearchItemUoms'), {
                productNo: productNo,
                fromStoreCode: $('#txtFromStoreCode').val(),
                editVoucherNo: getEditNoParameter()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    showError(pick(response, 'message', 'Message'));
                    return;
                }

                var data = pick(response, 'data', 'Data') || [];
                renderUomRows(data);
                $('#UomModal').modal('show');
            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Unable to load UOM details.', 'تعذر تحميل تفاصيل الوحدة.')));
            });
        }

        function renderUomRows(data) {
            var html = '';

            if (!data.length) {
                $('#tblUomSearch tbody').html('<tr><td colspan="6" class="text-center">' + esc(t('No UOM details found.', 'لم يتم العثور على تفاصيل الوحدة.')) + '</td></tr>');
                return;
            }

            $.each(data, function (_, item) {
                html += buildDataRow('uom-row', item, false);
            });

            $('#tblUomSearch tbody').html(html);
        }

        function selectDataRow($dataRow, closeModalId) {
            var data = rowData($dataRow);
            if (bindItemToSelectedRow(data)) $(closeModalId).modal('hide');
        }

        function refreshBalance($row) {
            var barcode = $.trim($row.find('.barcode').val());
            var uomid = parseInt($row.find('.uomid').val() || '0', 10);
            if (!barcode || !uomid) return;

            $.get(url('urlGetStoreBalance'), {
                storeCode: $('#txtFromStoreCode').val(),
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
            $('#TransferVoucherTable tbody tr').each(function () {
                refreshBalance($(this));
            });
        }

        function collectRows() {
            var rows = [];

            $('#TransferVoucherTable tbody tr').each(function (index) {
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
                    Packing: num($row.find('.packing').val()),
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

        function parseVoucherDate(value) {
            value = $.trim(value || '');
            var match = /^(\d{2})-(\d{2})-(\d{4})$/.exec(value);
            if (!match) return null;

            var day = parseInt(match[1], 10);
            var month = parseInt(match[2], 10) - 1;
            var year = parseInt(match[3], 10);
            var date = new Date(year, month, day);

            if (date.getFullYear() !== year || date.getMonth() !== month || date.getDate() !== day) return null;
            date.setHours(0, 0, 0, 0);
            return date;
        }

        function normalizeVoucherDateText(value) {
            value = $.trim(value || '').replace(/[\/.]/g, '-');
            if (!value) return '';

            var iso = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(value);
            if (iso) return pad(parseInt(iso[3], 10)) + '-' + pad(parseInt(iso[2], 10)) + '-' + iso[1];

            var normal = /^(\d{1,2})-(\d{1,2})-(\d{4})$/.exec(value);
            if (normal) return pad(parseInt(normal[1], 10)) + '-' + pad(parseInt(normal[2], 10)) + '-' + normal[3];

            return value;
        }

        function validateTransactionDate(moveToItems) {
            var normalized = normalizeVoucherDateText($('#txtTransDate').val());
            $('#txtTransDate').val(normalized);

            var voucherDate = parseVoucherDate(normalized);
            if (!voucherDate) {
                showError(t('Enter a valid Transaction Date in DD-MM-YYYY format.', 'أدخل تاريخ تحويل صحيح بصيغة يوم-شهر-سنة.'), 'txtTransDate');
                return false;
            }

            var today = new Date();
            today.setHours(0, 0, 0, 0);
            if (voucherDate > today) {
                showError(t('Future Transaction Date is not allowed.', 'لا يسمح بتاريخ تحويل مستقبلي.'), 'txtTransDate');
                return false;
            }

            $('#txtTransDate').removeClass('tv-error');
            $('.tv-field-error[data-for="txtTransDate"]').empty();

            if (moveToItems) {
                if (!ensureStoresSelected()) return false;
                focusControl($('#TransferVoucherTable tbody tr:first .item-code'), 80);
            }
            return true;
        }

        function validateVoucher() {
            clearMessages();

            if (!ensureStoresSelected()) return false;
            if (!validateTransactionDate(false)) return false;
            if (!$('#chkChecked').is(':checked')) {
                showError(t('Please tick Checked before saving.', 'يرجى وضع علامة تم الفحص قبل الحفظ.'), $('#chkChecked'));
                return false;
            }

            var rows = collectRows();
            if (!rows.length) {
                showError(t('Please enter at least one item.', 'يرجى إدخال صنف واحد على الأقل.'), $('#TransferVoucherTable tbody tr:first .item-code'));
                return false;
            }

            var keys = {};
            var stockKeys = {};
            for (var i = 0; i < rows.length; i++) {
                var row = rows[i];

                if (!row.ProductNo) {
                    showError(t('Invalid or unresolved Item Code/Barcode in row ', 'كود الصنف أو الباركود غير صحيح أو غير مرتبط في الصف ') + (i + 1) + ': ' + (row.TypedCode || '') + '.', $('#TransferVoucherTable tbody tr').eq(i).find('.item-code'));
                    return false;
                }
                if (!row.Barcode) {
                    showError(t('Barcode is missing for item ', 'الباركود غير موجود للصنف ') + row.ProductNo + '.', $('#TransferVoucherTable tbody tr').eq(i).find('.item-code'));
                    return false;
                }
                if (!row.Uomid || !row.UomName) {
                    showError(t('UOM is missing for item ', 'الوحدة غير موجودة للصنف ') + row.ProductNo + '.', $('#TransferVoucherTable tbody tr').eq(i).find('.uom-name'));
                    return false;
                }
                if (row.Qty <= 0) {
                    showError(t('Qty must be greater than zero for item ', 'يجب أن تكون الكمية أكبر من صفر للصنف ') + row.ProductNo + '.', $('#TransferVoucherTable tbody tr').eq(i).find('.qty'));
                    return false;
                }
                if (row.Qty > row.Balance) {
                    showError(t('Qty cannot be greater than balance for item ', 'لا يمكن أن تكون الكمية أكبر من الرصيد للصنف ') + row.ProductNo + '. ' +
                        t('Balance: ', 'الرصيد: ') + money(row.Balance), $('#TransferVoucherTable tbody tr').eq(i).find('.qty'));
                    return false;
                }

                var key = (row.ProductNo + '|' + row.Barcode + '|' + row.Uomid).toLowerCase();
                if (keys[key]) {
                    showError(t('Duplicate Product/Barcode/UOM is not allowed: ', 'لا يسمح بتكرار الصنف/الباركود/الوحدة: ') + row.ProductNo + '.', $('#TransferVoucherTable tbody tr').eq(i).find('.item-code'));
                    return false;
                }
                keys[key] = true;

                var stockKey = (row.Barcode + '|' + row.Uomid).toLowerCase();
                if (stockKeys[stockKey]) {
                    showError(t('Duplicate Barcode/UOM stock line is not allowed: ', 'لا يسمح بتكرار الباركود/الوحدة في حركة المخزون: ') + row.Barcode + '.', $('#TransferVoucherTable tbody tr').eq(i).find('.uom-name'));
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
                VoucherNo: parseInt($('#txtTransNo').val() || '0', 10) || null,
                VoucherType: 'TRANSFER',
                VoucherDate: $('#txtTransDate').val(),
                FinancialYear: $('#txtYear').val(),
                FromStoreCode: $('#txtFromStoreCode').val(),
                ToStoreCode: $('#txtToStoreCode').val(),
                SupplierCode: '',
                Remarks: $('#txtRemarks').val(),
                IsChecked: $('#chkChecked').is(':checked'),
                Items: collectRows()
            };

            $('#btnSave').prop('disabled', true);

            $.ajax({
                url: url('urlSaveTransfer'),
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
                showMessage(pick(response, 'message', 'Message') || t('Transfer saved successfully.', 'تم حفظ سند التحويل بنجاح.'));
                loadTransfer(voucherNo, true);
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

        function openTransferSearch() {
            if (!$.trim($('#txtFromStoreCode').val()) || !$.trim($('#txtFromStoreName').val())) {
                showError(t('Select From Store before searching transfers.', 'اختر مخزن التحويل منه قبل البحث.'), 'txtFromStoreCode');
                return;
            }

            $('#txtFindTransNo').val('');
            $('#tblTransferSearch tbody').empty();
            searchTransfers();
            $('#TransferSearchModal').modal('show');
        }

        function searchTransfers() {
            $.get(url('urlSearchTransfers'), {
                transNo: $('#txtFindTransNo').val(),
                fromStoreCode: $('#txtFromStoreCode').val()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    showError(pick(response, 'message', 'Message'));
                    return;
                }

                var data = pick(response, 'data', 'Data') || [];
                var html = '';

                $.each(data, function (_, voucher) {
                    html += '<tr class="transfer-row" data-no="' + esc(pick(voucher, 'VoucherNo', 'voucherNo')) + '">' +
                        '<td>' + esc(pick(voucher, 'VoucherNo', 'voucherNo')) + '</td>' +
                        '<td>' + esc(formatDate(pick(voucher, 'VoucherDate', 'voucherDate'))) + '</td>' +
                        '<td>' + esc(pick(voucher, 'FromStoreCode', 'fromStoreCode')) + '</td>' +
                        '<td>' + esc(pick(voucher, 'FromStoreName', 'fromStoreName')) + '</td>' +
                        '<td>' + esc(pick(voucher, 'ToStoreCode', 'toStoreCode')) + '</td>' +
                        '<td>' + esc(pick(voucher, 'ToStoreName', 'toStoreName')) + '</td>' +
                        '<td class="text-right">' + money(pick(voucher, 'NetCost', 'netCost')) + '</td>' +
                        '<td>' + esc(pick(voucher, 'StatusText', 'statusText') || pick(voucher, 'Status', 'status')) + '</td>' +
                        '</tr>';
                });

                if (!html) html = '<tr><td colspan="8" class="text-center">' + esc(t('No transfer found.', 'لم يتم العثور على تحويل.')) + '</td></tr>';
                $('#tblTransferSearch tbody').html(html);
            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Unable to search transfers.', 'تعذر البحث عن التحويلات.')));
            });
        }

        function loadTransfer(voucherNo, keepMessage) {
            $.get(url('urlGetTransfer'), {
                transNo: voucherNo,
                fromStoreCode: $('#txtFromStoreCode').val()
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    showError(pick(response, 'message', 'Message'));
                    return;
                }

                var voucher = pick(response, 'data', 'Data');
                $('#txtTransNo').val(pick(voucher, 'VoucherNo', 'voucherNo'));
                $('#txtTransDate').val(formatDate(pick(voucher, 'VoucherDate', 'voucherDate')));
                $('#txtYear').val(pick(voucher, 'FinancialYear', 'financialYear') || $('#hdnFinancialYear').val());
                var loadedFromStoreCode = $.trim(pick(voucher, 'FromStoreCode', 'fromStoreCode'));
                $('#txtFromStoreCode').val(loadedFromStoreCode);
                $('#txtFromStoreCode').data('resolved-store-code', loadedFromStoreCode);
                $('#txtFromStoreName').val(pick(voucher, 'FromStoreName', 'fromStoreName'));
                $('#txtToStoreCode').val(pick(voucher, 'ToStoreCode', 'toStoreCode'));
                $('#txtToStoreName').val(pick(voucher, 'ToStoreName', 'toStoreName'));
                $('#txtRemarks').val(pick(voucher, 'Remarks', 'remarks'));
                $('#chkChecked').prop('checked', pick(voucher, 'IsChecked', 'isChecked') === true);
                $('#txtNetCost,#txtGrandTotalCost').val(money(pick(voucher, 'NetCost', 'netCost')));
                $('#txtNetSale,#txtGrandTotalSale').val(money(pick(voucher, 'NetSale', 'netSale')));

                $('#TransferVoucherTable tbody').empty();
                var items = pick(voucher, 'Items', 'items') || [];

                $.each(items, function (_, line) {
                    addRow({
                        ProductNo: pick(line, 'ProductNo', 'productNo'),
                        Barcode: pick(line, 'Barcode', 'barcode'),
                        ItemName: pick(line, 'ItemName', 'itemName'),
                        Uomid: pick(line, 'Uomid', 'uomid'),
                        UomName: pick(line, 'UomName', 'uomName'),
                        Qty: pick(line, 'Qty', 'qty'),
                        Packing: pick(line, 'Packing', 'packing'),
                        UnitCost: pick(line, 'UnitCost', 'unitCost'),
                        UnitPrice: pick(line, 'UnitPrice', 'unitPrice'),
                        SupplierCode: pick(line, 'SupplierCode', 'supplierCode'),
                        SupplierName: pick(line, 'SupplierName', 'supplierName'),
                        Balance: pick(line, 'Balance', 'balance')
                    });
                });

                while ($('#TransferVoucherTable tbody tr').length < 5) addRow();

                var status = (pick(voucher, 'Status', 'status') || '').toString().toUpperCase();
                setMode('EDIT', status);
                recalcAll();
                $('#TransferSearchModal').modal('hide');
                if (keepMessage) {
                    $('#btnSave').prop('disabled', true);
                } else {
                    clearMessages();
                }


            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Unable to load transfer.', 'تعذر تحميل التحويل.')));
            });
        }

        function deleteVoucher() {
            if (currentMode() !== 'EDIT') {
                showError(t('Open a saved transfer first.', 'افتح تحويلاً محفوظاً أولاً.'));
                return;
            }

            if (($('#hdnLoadedStatus').val() || '').toUpperCase() === 'CANCELLED') {
                showError(t('Voucher is already cancelled.', 'السند ملغي بالفعل.'));
                return;
            }

            var voucherNo = currentEditVoucherNo();
            if (!voucherNo) {
                showError(t('Transfer No is required.', 'رقم التحويل مطلوب.'));
                return;
            }

            if (!window.confirm(t('Cancel this transfer voucher?', 'هل تريد إلغاء سند التحويل؟'))) return;

            $.ajax({
                url: url('urlDeleteTransfer'),
                type: 'POST',
                data: JSON.stringify({
                    VoucherNo: voucherNo,
                    VoucherType: 'TRANSFER',
                    FromStoreCode: $('#txtFromStoreCode').val(),
                    ToStoreCode: $('#txtToStoreCode').val(),
                    Remarks: $.trim($('#txtRemarks').val()) || t('Cancelled from Transfer Voucher screen', 'تم الإلغاء من شاشة سند التحويل')
                }),
                contentType: 'application/json; charset=utf-8'
            }).done(function (response) {
                if (pick(response, 'success', 'Success') !== true) {
                    showError(pick(response, 'message', 'Message'));
                    return;
                }

                setMode('EDIT', 'CANCELLED');
                showMessage(pick(response, 'message', 'Message') || t('Transfer cancelled.', 'تم إلغاء التحويل.'));
                refreshAllBalances();
            }).fail(function (xhr) {
                showError(readAjaxError(xhr, t('Cancel failed.', 'فشل الإلغاء.')));
            });
        }

        function printVoucher() {
            var voucherNo = currentEditVoucherNo();
            if (currentMode() !== 'EDIT' || !voucherNo) {
                showError(t('Save or open a transfer voucher before printing.', 'احفظ أو افتح سند تحويل قبل الطباعة.'));
                return;
            }

            var printUrl = url('urlPrintTransfer')
                + '?transNo=' + encodeURIComponent(voucherNo)
                + '&fromStoreCode=' + encodeURIComponent($('#txtFromStoreCode').val());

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
            if (!$('#TransferVoucherTable tbody tr').length) addRow();
            renumberRows();
            recalcAll();
        }

        function bindEvents() {
            $('#btnNew').on('click', clearVoucher);
            $('#btnSave').on('click', saveVoucher);
            $('#btnInvDelete').on('click', deleteVoucher);
            $('#btnAddRow').on('click', function () { addRow(); focusControl($('#TransferVoucherTable tbody tr:last .item-code'), 60); });
            $('#btnDeleteRow').on('click', deleteSelectedRow);
            $('#btnFind,#btnTransSearch').on('click', openTransferSearch);
            $('#btnPrint').on('click', printVoucher);
            $('#btnExit').on('click', function () { window.location.href = '/Sales/TouchPOS'; });

            $('#btnTransDatePicker').on('click', function () {
                if (!$(this).prop('disabled') && window.transferVoucherDatepicker) {
                    window.transferVoucherDatepicker.call($('#txtTransDate'), 'show');
                }
            });

            $('#btnFromStoreSearch').on('click', function () { openStoreModal('FROM'); });
            $('#btnToStoreSearch').on('click', function () { openStoreModal('TO'); });
            $('#btnStoreModalSearch').on('click', searchStores);
            $('#txtStoreSearchCode,#txtStoreSearchName').on('keydown', function (event) {
                if (event.key === 'Enter') {
                    event.preventDefault();
                    searchStores();
                }
            });

            $('#txtFromStoreCode')
                .on('input', function () { handleStoreCodeInput('FROM', this.value); })
                .on('blur', function () { resolveStoreByCode('FROM', this.value); });

            $('#txtToStoreCode')
                .on('input', function () { handleStoreCodeInput('TO', this.value); })
                .on('blur', function () { resolveStoreByCode('TO', this.value); });

            $('#txtTransDate').on('blur', function () {
                if ($.trim(this.value)) validateTransactionDate(false);
            });

            $('#btnItemModalSearch').on('click', searchItems);
            $('#txtItemSearchTerm,#txtItemSupplier,#txtItemCost,#txtItemSale').on('keydown', function (event) {
                if (event.key === 'Enter') {
                    event.preventDefault();
                    searchItems();
                }
            });

            $('#btnFindTransferSearch').on('click', searchTransfers);
            $('#txtFindTransNo').on('keydown', function (event) {
                if (event.key === 'Enter') {
                    event.preventDefault();
                    searchTransfers();
                }
            });

            $(document).on('click', '#TransferVoucherTable tbody tr', function () {
                $('#TransferVoucherTable tbody tr').removeClass('selected-row');
                selectedRow = $(this).addClass('selected-row');
            });

            $(document).on('click', '.btn-row-item', function () {
                openItemModal($(this).closest('tr'));
            });

            $(document).on('click', '.btn-row-uom', function () {
                openUomModal($(this).closest('tr'));
            });

            $(document).on('keydown', '.item-code', function (event) {
                if (event.key === 'Enter') {
                    event.preventDefault();
                    resolveTypedItem($(this).closest('tr'));
                }
            });

            $(document).on('blur', '.item-code', function () {
                resolveTypedItem($(this).closest('tr'));
            });

            $(document).on('input', '.item-code', function () {
                var $row = $(this).closest('tr');
                if ($.trim($(this).val()) !== $.trim($row.find('.product-no').val())) {
                    $row.removeData('resolved-code');
                }
            });

            $(document).on('keypress', '.qty', function (event) {
                var charCode = event.which || event.keyCode;
                var value = $(this).val() || '';

                if (charCode === 8 || charCode === 0) return true;
                if (charCode === 46) return value.indexOf('.') === -1;
                if (charCode < 48 || charCode > 57) {
                    event.preventDefault();
                    return false;
                }
                return true;
            });

            $(document).on('input', '.qty', function () {
                recalcRow($(this).closest('tr'));
                recalcAll();
            });

            $(document).on('blur', '.qty', function () {
                $(this).val(money($(this).val()));
                recalcRow($(this).closest('tr'));
            });

            $(document).on('click', '.store-row,.item-row,.uom-row,.transfer-row', function () {
                $(this).siblings().removeClass('modal-selected-row');
                $(this).addClass('modal-selected-row');
            });

            $(document).on('dblclick', '.store-row', function () {
                setStore($(this).data('code'), $(this).data('name'));
            });

            $(document).on('dblclick', '.item-row', function () {
                selectDataRow($(this), '#ItemModal');
            });

            $(document).on('dblclick', '.uom-row', function () {
                selectDataRow($(this), '#UomModal');
            });

            $(document).on('dblclick', '.transfer-row', function () {
                loadTransfer(parseInt($(this).data('no') || '0', 10), false);
            });

            $('.required-field').on('input', function () {
                $(this).removeClass('tv-error');
                $('.tv-field-error[data-for="' + this.id + '"]').empty();
            });





            $(document).on('keydown',
                '#txtFromStoreCode, #txtToStoreCode, #txtTransDate, ' +
                '#txtRemarks, .item-code, .qty',
                function (event) {
                    if (event.key !== 'Enter') return;
                    event.preventDefault();

                    var $current = $(this);
                    var id = $current.attr('id') || '';
                    var className = $current.attr('class') || '';

                    // Store code fields
                    if (id === 'txtFromStoreCode') {
                        resolveStoreByCode('FROM', $current.val());
                        return;
                    }
                    if (id === 'txtToStoreCode') {
                        resolveStoreByCode('TO', $current.val());
                        return;
                    }

                    // Date field
                    if (id === 'txtTransDate') {
                        validateTransactionDate(true);
                        return;
                    }

                    // Item code field
                    if (className.indexOf('item-code') > -1) {
                        resolveTypedItem($current.closest('tr'));
                        return;
                    }

                    // Qty field - next row item code pe jaao
                    //if (className.indexOf('qty') > -1) {
                    //    var $currentRow = $current.closest('tr');
                    //    var $nextRow = $currentRow.next('tr');
                    //    if ($nextRow.length) {
                    //        $nextRow.find('.item-code').focus();
                    //    } else {
                    //        // Last row hai - new row add karo
                    //        addRow();
                    //        window.setTimeout(function () {
                    //            $('#TransferVoucherTable tbody tr:last')
                    //                .find('.item-code').focus();
                    //        }, 100);
                    //    }
                    //    return;
                    //}

                    // Qty field - validate stock before moving to next row
                    if (className.indexOf('qty') > -1) {

                        var $currentRow = $current.closest('tr');
                        var productNo = $.trim($currentRow.find('.product-no').val());
                        var qty = num($current.val());
                        var balance = num($currentRow.find('.balance').val());

                        $current.val(money(qty));
                        recalcAll();

                        // Validate selected item
                        if (!productNo) {
                            showError(
                                t('Select a valid item first.',
                                    'اختر صنفاً صحيحاً أولاً.'),
                                $currentRow.find('.item-code')
                            );
                            return;
                        }

                        // Validate quantity
                        if (qty <= 0) {
                            showError(
                                t('Qty must be greater than zero.',
                                    'يجب أن تكون الكمية أكبر من صفر.'),
                                $current
                            );
                            return;
                        }

                        // Validate available stock
                        if (qty > balance) {
                            showError(
                                t('Qty cannot be greater than balance. Balance: ',
                                    'لا يمكن أن تكون الكمية أكبر من الرصيد. الرصيد: ')
                                + money(balance),
                                $current
                            );
                            return;
                        }

                        $current.removeClass('tv-error');
                        $('#tvPageMessage').hide();

                        // Move to next row after successful validation
                        var $nextRow = $currentRow.next('tr');

                        if ($nextRow.length) {
                            $nextRow.find('.item-code').focus();
                        } else {
                            addRow();
                            window.setTimeout(function () {
                                $('#TransferVoucherTable tbody tr:last')
                                    .find('.item-code').focus();
                            }, 100);
                        }

                        return;
                    }

                });
        }

        $(document).ready(function () {
            bindEvents();

            if (window.transferVoucherDatepicker) {
                window.transferVoucherDatepicker.call($('#txtTransDate'), {
                    dateFormat: 'dd-mm-yy',
                    changeMonth: true,
                    changeYear: true,
                    maxDate: 0,
                    showOtherMonths: true,
                    selectOtherMonths: true,

                    beforeShow: function (input, inst) {
                        window.setTimeout(function () {
                            $('#ui-datepicker-div').css({
                                'z-index': 999999,      /* Grid header ke upar lane ke liye */
                                'position': 'absolute'
                            });
                        }, 10);
                    },
                    onSelect: function () {
                        validateTransactionDate(true);
                    },
                    onClose: function () {
                        if ($.trim(this.value)) validateTransactionDate(false);
                    }
                });
            }


            clearVoucher();
        });

    })(window.jQuery);
})();
