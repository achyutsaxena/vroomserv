import { useEffect, useState } from 'react';
import { errorMessage } from '../../api/client.ts';
import { api } from '../../api/index.ts';
import type { EventCar, Skin } from '../../api/types.ts';
import { Dialog } from '../../components/Dialog.tsx';
import { Empty, LoadError, Loading, Thumb } from '../../components/ui.tsx';
import { trimSkins } from '../../lib/eventForm.ts';

export function SkinDialog(props: {
  name: string;
  car: EventCar;
  onChange: (skins: string[]) => void;
  onClose: () => void;
}) {
  const { car } = props;
  const [skins, setSkins] = useState<Skin[]>();
  const [error, setError] = useState('');
  const [attempt, setAttempt] = useState(0);
  const [slot, setSlot] = useState(0);

  useEffect(() => {
    let current = true;
    setError('');
    api.skins(car.carId, car.version).then(
      (list) => current && setSkins(list),
      (e: unknown) => current && setError(errorMessage(e)),
    );
    return () => {
      current = false;
    };
  }, [car.carId, car.version, attempt]);

  const chosen = car.skins[slot] ?? '';
  const nameOf = (id: string | undefined) => (id ? (skins?.find((s) => s.id === id)?.name ?? id) : 'Automatic');

  function choose(id: string) {
    const next = Array.from({ length: car.count }, (_, i) => car.skins[i] ?? '');
    next[slot] = id;
    props.onChange(trimSkins(next, car.count));
    if (slot < car.count - 1) setSlot(slot + 1);
  }

  return (
    <Dialog title={`Skins for ${props.name}`} onClose={props.onClose} className="skins">
      {car.count > 1 && (
        <div className="slot-list" role="group" aria-label="Which car">
          {Array.from({ length: car.count }, (_, i) => (
            <button key={i} type="button" aria-pressed={slot === i} onClick={() => setSlot(i)}>
              <b>Car {i + 1}</b>
              <span>{nameOf(car.skins[i])}</span>
            </button>
          ))}
        </div>
      )}
      {error ? (
        <LoadError message={error} retry={() => setAttempt((a) => a + 1)} />
      ) : !skins ? (
        <Loading what="skins" />
      ) : (
        <>
          {skins.length === 0 && <Empty>This car has no skins to choose from.</Empty>}
          <ul className="skin-grid">
            <li>
              <button type="button" aria-pressed={!chosen} onClick={() => choose('')}>
                <span className="auto" aria-hidden="true">Any skin</span>
                <span>Automatic</span>
              </button>
            </li>
            {skins.map((s) => (
              <li key={s.id}>
                <button type="button" aria-pressed={chosen === s.id} onClick={() => choose(s.id)}>
                  <Thumb src={s.thumbUrl} />
                  <span>{s.name}</span>
                </button>
              </li>
            ))}
          </ul>
        </>
      )}
      <div className="actions">
        <button type="button" className="btn" onClick={() => props.onChange([])}>
          All automatic
        </button>
        <button type="button" className="btn go" onClick={props.onClose}>
          Done
        </button>
      </div>
    </Dialog>
  );
}
