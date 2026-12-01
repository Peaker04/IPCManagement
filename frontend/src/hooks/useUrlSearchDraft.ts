import { useEffect, useState } from 'react';

interface SearchDraft {
  urlValue: string;
  text: string;
  pendingUrlValue: string | null;
}

export function useUrlSearchDraft(urlValue: string, commit: (value: string) => void) {
  const [draft, setDraft] = useState<SearchDraft>({ urlValue, text: urlValue, pendingUrlValue: null });
  if (draft.urlValue !== urlValue) {
    // A navigation acknowledging our last search may arrive after newer edits.
    setDraft({ urlValue, text: draft.pendingUrlValue === urlValue ? draft.text : urlValue, pendingUrlValue: null });
  }

  const { text, pendingUrlValue } = draft;
  useEffect(() => {
    if (text === urlValue || pendingUrlValue !== null) return;
    const timeout = setTimeout(() => {
      setDraft(current => ({ ...current, pendingUrlValue: text }));
      commit(text);
    }, 250);
    return () => clearTimeout(timeout);
  }, [text, urlValue, pendingUrlValue, commit]);

  return [text, (next: string) => setDraft(current => ({ ...current, text: next }))] as const;
}
