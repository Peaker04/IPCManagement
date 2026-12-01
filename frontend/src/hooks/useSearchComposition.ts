import { useLayoutEffect, useRef, useState, type ChangeEvent, type CompositionEvent, type FormEvent, type KeyboardEvent } from 'react';

export function useSearchComposition(value: string, onValueChange: (value: string) => void) {
  const inputRef = useRef<HTMLInputElement>(null);
  const composing = useRef(false);
  const [initialValue] = useState(value);
  const publishedValue = useRef(value);

  // Keyboard hooks such as UniKey emit ordinary backspaces and insertions in sequence.
  // Let the browser own every edit and write to the DOM only for an external value change.
  useLayoutEffect(() => {
    const input = inputRef.current;
    if (!input || value === publishedValue.current) return;
    publishedValue.current = value;
    if (input.value !== value) input.value = value;
  }, [value]);

  function publish(next: string) {
    if (next === publishedValue.current) return;
    publishedValue.current = next;
    onValueChange(next);
  }

  function onInput(event: FormEvent<HTMLInputElement>) {
    if (!composing.current && !(event.nativeEvent as InputEvent).isComposing) {
      publish(event.currentTarget.value);
    }
  }

  function onChange(event: ChangeEvent<HTMLInputElement>) {
    if (event.nativeEvent.type === 'change' && !composing.current) publish(event.currentTarget.value);
  }

  function onCompositionStart() {
    composing.current = true;
  }

  function onCompositionEnd(event: CompositionEvent<HTMLInputElement>) {
    composing.current = false;
    publish(event.currentTarget.value);
  }

  function isComposingKey(event: KeyboardEvent<HTMLInputElement>) {
    return composing.current || event.nativeEvent.isComposing || event.keyCode === 229;
  }

  return {
    inputRef,
    inputProps: { defaultValue: initialValue, onInput, onChange, onCompositionStart, onCompositionEnd },
    isComposingKey,
  };
}
