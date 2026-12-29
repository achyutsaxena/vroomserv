import { useCallback, useEffect, useState } from 'react';
import { api } from '../api/index.ts';
import type { DownloadPlan, PlanItem } from '../api/types.ts';
import { partUrl, modUrl } from '../lib/download.ts';
import { formatBytes } from '../lib/format.ts';
import { entryKey, findEntry, haveSummary, itemNames, neededSummary } from '../lib/library.ts';
import { useApp } from '../state/app.tsx';
import { useResource } from '../state/useResource.ts';
import { DownloadLink } from './DownloadLink.tsx';
import { LoadError, Loading, Thumb } from './ui.tsx';

const kindName = (item: PlanItem) => (item.kind === 'car' ? 'Car' : 'Track');

/** The signed-in user's download plan, loaded again when helpers, the catalogue or the event change. */
function usePlan(eventId: number) {
  const { people, catalogue, events } = useApp();
  const fetcher = useCallback(() => api.downloadPlan(eventId), [eventId]);
  const plan = useResource(fetcher);
  const { reload } = plan;
  useEffect(() => {
    void reload();
  }, [reload, people.receivedAt, catalogue.receivedAt, events.receivedAt]);
  return plan;
}

/** An item the user does not download: already there, to be owned, or shared by nobody. */
function Other({ item, text, own, pictured }: { item: PlanItem; text: string; own?: boolean; pictured: boolean }) {
  const { catalogue } = useApp();
  const data = catalogue.data;
  const image =
    item.kind === 'car'
      ? findEntry(data?.cars ?? [], item.id, item.version || null)?.thumbUrl
      : findEntry(data?.tracks ?? [], item.id, item.version || null)?.layouts[0]?.previewUrl;
  return (
    <li className={pictured ? 'need' : 'zip'}>
      {pictured && <Thumb src={image} />}
      <div>
        <h3>{item.name}</h3>
        <span className="dim">{kindName(item)}</span>
      </div>
      <span className={own ? 'ok' : 'dim'}>{text}</span>
    </li>
  );
}

function SingleMods({ plan, reload }: { plan: DownloadPlan; reload: () => void }) {
  const [open, setOpen] = useState(false);
  return (
    <div className="phone-only singles">
      <button type="button" className="link tan" aria-expanded={open} onClick={() => setOpen(!open)}>
        Choose single mods
      </button>
      {open && (
        <ul>
          {plan.parts.flatMap((part) =>
            part.items.map((item) => (
              <li className="zip" key={`${item.kind}-${entryKey(item)}`}>
                <div>
                  <h3>{item.name}</h3>
                  <span className="dim">
                    {formatBytes(item.sizeBytes)}, from {part.username}
                  </span>
                </div>
                {part.online ? (
                  <DownloadLink
                    className="tan"
                    href={modUrl(item.kind, item.id, item.version)}
                    label={`Download ${item.name}`}
                    onError={reload}
                  >
                    Download
                  </DownloadLink>
                ) : (
                  <span className="dim">Offline</span>
                )}
              </li>
            )),
          )}
        </ul>
      )}
    </div>
  );
}

/**
 * What an event needs, one download per person. The Race screen lists what the user already has with
 * pictures; the box on Downloads only says so.
 */
export function Plan({ eventId, pictured = false }: { eventId: number; pictured?: boolean }) {
  const { data: plan, error, reload } = usePlan(eventId);
  if (!plan) return error ? <LoadError message={error} retry={() => void reload()} /> : <Loading what="the mods" />;

  const needed = neededSummary(plan);
  const have = haveSummary(plan);
  const again = () => void reload();

  return (
    <>
      <p className="dim">
        {needed ? (
          <>
            <span className="wide-only">You need </span>
            {needed}
          </>
        ) : plan.have.length === 0 && plan.original.length > 0 ? (
          'This race only uses original content.'
        ) : (
          'You have everything to download.'
        )}
      </p>
      <ul className="plan">
        {plan.parts.map((part) => (
          <li className="zip" key={part.userId}>
            <div>
              <h3>From {part.username}</h3>
              <span className="dim">
                {[itemNames(part.items), formatBytes(part.sizeBytes)].filter(Boolean).join(', ')}
              </span>
            </div>
            {part.online ? (
              <DownloadLink
                className="btn sm go"
                href={partUrl(eventId, part.userId)}
                label={`Download from ${part.username}`}
                onError={again}
              >
                Download
              </DownloadLink>
            ) : (
              <span className="dim">Offline</span>
            )}
          </li>
        ))}
        {plan.missing.map((item) => (
          <Other key={`${item.kind}-${entryKey(item)}`} item={item} text="Nobody shares this" pictured={false} />
        ))}
        {plan.original.map((item) => (
          <Other key={`${item.kind}-${entryKey(item)}`} item={item} text="You need to own this" pictured={pictured} />
        ))}
        {pictured &&
          plan.have.map((item) => (
            <Other key={`${item.kind}-${entryKey(item)}`} item={item} text="You have this" own pictured />
          ))}
      </ul>
      {!pictured && have && <p className="ok had">{have}</p>}
      {plan.parts.length > 0 && <SingleMods plan={plan} reload={again} />}
    </>
  );
}
