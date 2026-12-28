<script lang="ts">
  import { t, dateLocale } from '#lib/i18n.svelte.js';
  import { untrack } from 'svelte';
  import Calendar from '@lucide/svelte/icons/calendar-days';
  import Clock from '@lucide/svelte/icons/clock';
  import {
    dateDisplay,
    dateFormat,
    maskDate,
    parseDateField,
    type FieldType
  } from '#lib/utils/dateFields.js';

  const uid = $props.id();
  let {
    value = $bindable(''),
    type = 'datetime-local',
    label,
    required = false,
    min = '',
    max = '',
    disabled = false,
    id = uid
  }: {
    value?: string;
    type?: FieldType;
    label: string;
    required?: boolean;
    min?: string;
    max?: string;
    disabled?: boolean;
    id?: string;
  } = $props();
  let field: HTMLInputElement;
  let picker: HTMLInputElement;
  let text = $state(untrack(() => dateDisplay(value, type)));
  let touched = $state(false);
  let parsed = $derived(parseDateField(text, type, min, max));
  let errorText = $derived(parsed.error.startsWith('Enter DD') || parsed.error.startsWith('Enter HH') ? t(parsed.error, 'Nhập đầy đủ '+dateFormat(type)+'.') : parsed.error === 'Enter a valid day, month and year.' ? t(parsed.error,'Ngày, tháng hoặc năm không hợp lệ.') : parsed.error.startsWith('Use a time') ? t(parsed.error,'Giờ phải trong khoảng 00:00–23:59.') : parsed.error.startsWith('Earliest allowed: ') ? t(parsed.error,'Sớm nhất: '+parsed.error.slice(18)) : parsed.error.startsWith('Latest allowed: ') ? t(parsed.error,'Muộn nhất: '+parsed.error.slice(16)) : parsed.error);
  // A partial edit clears the bound ISO value but stays visible until corrected.
  $effect(() => {
    const incoming = value;
    if (incoming !== untrack(() => parsed.value)) {
      text = dateDisplay(incoming, type);
      touched = false;
    }
  });
  $effect(() => {
    field?.setCustomValidity(errorText);
  });
  function edit(input: HTMLInputElement) {
    let raw = input.value;
    const offset = input.selectionStart ?? raw.length;
    const before = raw.slice(0, offset).replace(/\D/g, '').length;
    text = maskDate(raw, type);
    input.value = text;
    let pos = 0,
      digits = 0;
    while (pos < text.length && digits < before) {
      if (/\d/.test(text[pos])) digits++;
      pos++;
    }
    input.setSelectionRange(pos, pos);
    value = parsed.value;
    touched = text.length === dateFormat(type).length;
  }
</script>

<div class="date-field">
  <div class="date-wrap">
    <input
      {id}
      bind:this={field}
      type="text"
      inputmode="numeric"
      autocomplete="off"
      value={text}
      placeholder={dateFormat(type)}
      aria-label={label}
      aria-describedby={uid + '-error'}
      aria-invalid={!!parsed.error && touched}
      {required}
      {disabled}
      oninput={(e) => edit(e.currentTarget)}
      onblur={() => (touched = true)}
      oninvalid={() => (touched = true)}
    />
    <button
      type="button"
      title={t('Choose ', 'Chọn ') + label}
      aria-label={t('Choose ', 'Chọn ') + label}
      {disabled}
      onclick={() => (picker.showPicker ? picker.showPicker() : picker.focus())}
    >
      {#if type === 'time'}<Clock size={16} />{:else}<Calendar size={16} />{/if}
    </button>
    <input
      bind:this={picker}
      {type}
      class="picker"
      tabindex="-1"
      aria-label={t('Picker for ', 'Bộ chọn cho ') + label}
      value={value || ''}
      min={min || undefined}
      max={max || undefined}
      {disabled}
      onchange={(event) => {
        value = event.currentTarget.value;
        text = dateDisplay(value, type);
        touched = true;
      }}
    />
  </div>
  <span class="error" id={uid + '-error'} aria-live="polite">{touched ? errorText : ''}</span>
</div>

<style>
  .date-field {
    min-width: 0;
    flex: 1;
  }
  .date-wrap {
    position: relative;
    min-width: 0;
  }
  .date-wrap input[type='text'] {
    width: 100%;
    min-width: 0;
    font-size: 13px;
    font-variant-numeric: tabular-nums;
    padding: 9px 32px 9px 10px;
    letter-spacing: 0;
  }
  .date-wrap input[aria-invalid='true'] {
    border-color: #ca5045;
  }
  .picker {
    position: absolute;
    opacity: 0;
    pointer-events: none;
    inset: 0;
    width: 100%;
    height: 100%;
  }
  button {
    position: absolute;
    inset: 0 0 0 auto;
    display: grid;
    place-items: center;
    width: 32px;
    color: var(--muted);
  }
  .error {
    display: block;
    color: #bb423b;
    font-size: 12px;
    font-weight: 500;
  }
  .error:not(:empty) {
    margin-top: 4px;
  }
</style>
