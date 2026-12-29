import { useApp } from '../state/app.tsx';

/** Narrows the catalogue to one person's library. Null is everyone. */
export function PersonFilter(props: { value: number | null; onChange: (userId: number | null) => void; kind: string }) {
  const { people } = useApp();
  return (
    <span className="person">
      <select
        aria-label={`Show ${props.kind} from`}
        value={props.value ?? ''}
        onChange={(e) => props.onChange(e.target.value ? Number(e.target.value) : null)}
      >
        <option value="">Everyone</option>
        {(people.data ?? []).map((p) => (
          <option key={p.userId} value={p.userId}>
            {p.username}
          </option>
        ))}
      </select>
    </span>
  );
}
