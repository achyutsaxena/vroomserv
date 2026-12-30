import { branding } from '@branding';
import { useEffect, useRef, useState, type ChangeEvent, type CSSProperties } from 'react';
import { ApiError, errorMessage } from '../../api/client.ts';
import { api } from '../../api/index.ts';
import type { Branding as Saved, ColourName, Part } from '../../api/types.ts';
import { Dialog } from '../../components/Dialog.tsx';
import { Dot } from '../../components/ui.tsx';
import { startDownload } from '../../lib/download.ts';
import {
  changeBody, COLOURS, draftOf, flagIcon, hasChanges, normaliseHex, PARTS, variables, type Draft,
} from '../../lib/look.ts';
import { defaultColours, showLook, useSaved } from '../../look.ts';

const MB = 1024 * 1024;
const PNG = 'image/png';
const JPEG = 'image/jpeg';
const WEBP = 'image/webp';
const SVG = 'image/svg+xml';

/** `hint` says what may be chosen, `none` what is shown without a picture. The server decides in the end. */
const PICTURES: Record<Part, { label: string; hint: string; none: string; types: string[]; maxMB: number; build?: string }> = {
  logo: {
    label: 'Logo', hint: 'PNG, JPEG, WebP or SVG, up to 1 MB', none: 'None, so the name is shown',
    types: [PNG, JPEG, WEBP, SVG], maxMB: 1, build: branding.logo,
  },
  background: {
    label: 'Sign-in background', hint: 'PNG, JPEG or WebP, up to 5 MB', none: 'None, so stripes are shown',
    types: [PNG, JPEG, WEBP], maxMB: 5, build: branding.background,
  },
  icon: {
    label: 'Tab icon', hint: 'PNG or SVG, up to 1 MB', none: 'The default flag',
    types: [PNG, SVG], maxMB: 1, build: branding.favicon,
  },
};

/** An address for a chosen file, released again when it is no longer shown. */
function useFileUrl(file: File | null | undefined) {
  const [url, setUrl] = useState<string>();
  useEffect(() => {
    if (!file) return setUrl(undefined);
    const made = URL.createObjectURL(file);
    setUrl(made);
    return () => URL.revokeObjectURL(made);
  }, [file]);
  return url;
}

/** A button that opens the file picker. */
function FileButton(props: { label: string; name?: string; accept: string; disabled: boolean; onFile: (file: File) => void }) {
  const input = useRef<HTMLInputElement>(null);
  function chosen(event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0];
    // Cleared, so the same file can be chosen again.
    event.target.value = '';
    if (file) props.onFile(file);
  }
  return (
    <>
      <button type="button" className="btn sm" aria-label={props.name} disabled={props.disabled} onClick={() => input.current?.click()}>
        {props.label}
      </button>
      <input ref={input} type="file" accept={props.accept} hidden onChange={chosen} />
    </>
  );
}

/** The square picks a colour; the value under the name can also be typed. */
function Colour(props: { label: string; value: string; onChange: (value: string) => void; onReset?: () => void }) {
  const [typed, setTyped] = useState<string>();
  return (
    <div className="col">
      <input type="color" aria-label={props.label} value={props.value} onChange={(e) => props.onChange(e.target.value)} />
      <div>
        <h3>{props.label}</h3>
        <input
          className="hex"
          aria-label={`${props.label}, hex value`}
          spellCheck={false}
          maxLength={7}
          value={typed ?? props.value}
          onChange={(e) => {
            setTyped(e.target.value);
            // Six digits only while typing, or "#abc" would be taken before the rest arrives.
            const hex = /^#?[0-9a-f]{6}$/i.test(e.target.value) ? normaliseHex(e.target.value) : null;
            if (hex) props.onChange(hex);
          }}
          onBlur={() => setTyped(undefined)}
        />
      </div>
      {props.onReset && (
        <button type="button" className="link tan" aria-label={`Reset ${props.label}`} onClick={props.onReset}>
          Reset
        </button>
      )}
    </div>
  );
}

export function Branding() {
  const saved = useSaved();
  const [draft, setDraft] = useState<Draft>(() => draftOf(saved));
  const [errors, setErrors] = useState<Partial<Record<Part | 'name' | 'save' | 'brandfiles', string>>>({});
  const [busy, setBusy] = useState(false);
  const [loading, setLoading] = useState<{ file: File; name?: string | null; logo?: string | null } | null>(null);

  const files = {
    logo: useFileUrl(draft.pictures.logo),
    background: useFileUrl(draft.pictures.background),
    icon: useFileUrl(draft.pictures.icon),
  };
  /** The picture as it would look after saving. */
  const picture = (part: Part) =>
    files[part] ?? (draft.pictures[part] === null ? undefined : saved[part]) ?? PICTURES[part].build;

  const colours = { ...defaultColours, ...draft.colours };
  const style = variables(colours) as CSSProperties;
  const name = draft.name.trim() || branding.name;
  const logo = picture('logo');
  const dirty = hasChanges(draft, saved);

  function setColour(key: ColourName, value: string | undefined) {
    setDraft((d) => {
      const next = { ...d.colours };
      // The default is not stored.
      if (value && value !== defaultColours[key]) next[key] = value;
      else delete next[key];
      return { ...d, colours: next };
    });
  }

  function setPicture(part: Part, value: File | null | undefined) {
    setDraft((d) => {
      const pictures = { ...d.pictures };
      if (value === undefined) delete pictures[part];
      else pictures[part] = value;
      return { ...d, pictures };
    });
    setErrors((e) => ({ ...e, [part]: undefined }));
  }

  function choose(part: Part, file: File) {
    const { types, maxMB, hint } = PICTURES[part];
    // Some systems give no type; the server looks at the content anyway.
    const problem =
      file.type && !types.includes(file.type)
        ? `That file cannot be used here. Choose ${hint.split(',').slice(0, -1).join(',')}.`
        : file.size > maxMB * MB
          ? `That file is too large. It can be ${maxMB} MB at most.`
          : undefined;
    if (problem) setErrors((e) => ({ ...e, [part]: problem }));
    else setPicture(part, file);
  }

  /** The new look is the whole page's from now on, and the draft starts again from it. */
  function use(result: Saved) {
    showLook(result);
    setDraft(draftOf(result));
    setErrors({});
  }

  async function save() {
    setBusy(true);
    setErrors({});
    try {
      use(await api.saveBranding(changeBody(draft)));
    } catch (error) {
      const code = error instanceof ApiError ? error.code : undefined;
      const part = PARTS.find((p) => p === code);
      // A refused picture is not used.
      if (part) setPicture(part, undefined);
      setErrors({ [part ?? (code === 'name' ? 'name' : 'save')]: errorMessage(error) });
    } finally {
      setBusy(false);
    }
  }

  async function check(file: File) {
    setBusy(true);
    setErrors((e) => ({ ...e, brandfiles: undefined }));
    try {
      setLoading({ file, ...(await api.checkBrandfiles(file)) });
    } catch (error) {
      setErrors((e) => ({ ...e, brandfiles: errorMessage(error) }));
    } finally {
      setBusy(false);
    }
  }

  async function load(file: File) {
    setBusy(true);
    try {
      use(await api.loadBrandfiles(file));
    } catch (error) {
      setErrors((e) => ({ ...e, brandfiles: errorMessage(error) }));
    } finally {
      setLoading(null);
      setBusy(false);
    }
  }

  return (
    <>
      <div className="cols brand-cols">
        <div>
          <section aria-labelledby="pictures-title">
            <h2 id="pictures-title">Name and pictures</h2>
            <div className="need">
              <div>
                <label className="brand-name-label" htmlFor="brand-name">
                  Group name
                </label>
                <input
                  id="brand-name"
                  className="brand-name"
                  maxLength={40}
                  autoComplete="off"
                  placeholder={branding.name}
                  aria-invalid={Boolean(errors.name)}
                  value={draft.name}
                  onChange={(e) => {
                    const value = e.target.value;
                    setDraft((d) => ({ ...d, name: value }));
                  }}
                />
                {errors.name && (
                  <span className="er" role="alert">
                    {errors.name}
                  </span>
                )}
              </div>
            </div>
            {PARTS.map((part) => {
              const { label, hint, none, types } = PICTURES[part];
              const url = picture(part);
              const chosen = draft.pictures[part];
              return (
                <div className="need brand-pic" key={part}>
                  {part === 'background' ? (
                    <span
                      className={`th draft-look ${url ? '' : 'stripes'}`}
                      style={url ? { ...style, backgroundImage: `url("${url}")` } : style}
                    />
                  ) : (
                    <span className={`th draft-look ${part === 'logo' && !url ? 'words' : ''}`} style={style}>
                      {url ? (
                        <img src={url} alt="" />
                      ) : part === 'logo' ? (
                        name
                      ) : (
                        <img className="flag" src={flagIcon(colours)} alt="" />
                      )}
                    </span>
                  )}
                  <div>
                    <h3>{label}</h3>
                    <span className="dim">{url ? hint : none}</span>
                    {errors[part] && (
                      <span className="er" role="alert">
                        {errors[part]}
                      </span>
                    )}
                  </div>
                  <span className="pic-acts">
                    {(chosen || (chosen === undefined && saved[part])) && (
                      <button
                        type="button"
                        className="link tan"
                        aria-label={`Reset ${label}`}
                        onClick={() => setPicture(part, saved[part] ? null : undefined)}
                      >
                        Reset
                      </button>
                    )}
                    <FileButton
                      label="Choose"
                      name={`Choose ${label}`}
                      accept={types.join(',')}
                      disabled={busy}
                      onFile={(file) => choose(part, file)}
                    />
                  </span>
                </div>
              );
            })}
          </section>
          <section aria-labelledby="colours-title">
            <div className="row spread colours-head">
              <h2 id="colours-title">Colours</h2>
              <button type="button" className="link tan" onClick={() => setDraft((d) => ({ ...d, colours: {} }))}>
                Reset all<span className="wide-only"> colours</span>
              </button>
            </div>
            <div className="cg">
              {COLOURS.map(([key, , label]) => (
                <Colour
                  key={key}
                  label={label}
                  value={colours[key]}
                  onChange={(value) => setColour(key, value)}
                  onReset={draft.colours[key] ? () => setColour(key, undefined) : undefined}
                />
              ))}
            </div>
          </section>
        </div>
        <div>
          <section className="box" aria-labelledby="preview-title">
            <h2 id="preview-title">Preview</h2>
            <div className="pv draft-look" style={style} aria-hidden="true">
              <div className="pvh">
                {logo ? <img src={logo} alt="" /> : <span className="wordmark">{name}</span>}
                <span className="on">Race</span>
                <span className="dim">Events</span>
              </div>
              <div className="pvb">
                <p className="tan state-line">
                  <Dot />
                  Race running
                </p>
                <p className="pv-title">Road Atlanta</p>
                <p className="dim count">3 of 8 drivers</p>
                <div className="row">
                  <span className="btn sm go">Join</span>
                  <span className="btn sm stop">Stop race</span>
                </div>
                <div className="pv-tabs">
                  <span className="on">Cars</span>
                  <span>Tracks</span>
                </div>
              </div>
            </div>
          </section>
          <section className="box brandfiles" aria-labelledby="brandfiles-title">
            <h2 id="brandfiles-title">Brandfiles</h2>
            <p className="dim">One file with the name, pictures and colours. Load it on another server to give it the same look.</p>
            <div className="row">
              <button
                type="button"
                className="btn sm"
                onClick={() => {
                  setErrors((e) => ({ ...e, brandfiles: undefined }));
                  startDownload('/api/branding/brandfiles', (message) => setErrors((e) => ({ ...e, brandfiles: message })));
                }}
              >
                Save brandfiles
              </button>
              <FileButton label="Load brandfiles" accept=".zip,application/zip" disabled={busy} onFile={(file) => void check(file)} />
            </div>
            {dirty && <p className="dim small note-line">A saved file has the saved look, without your changes.</p>}
            {errors.brandfiles && (
              <span className="er" role="alert">
                {errors.brandfiles}
              </span>
            )}
          </section>
        </div>
      </div>

      {(dirty || errors.save) && (
        <>
          <div className="save-space" />
          <div className="save">
            <div>
              {errors.save ? (
                <span className="er" role="alert">
                  {errors.save}
                </span>
              ) : (
                <span className="wide-only">You have changes that are not saved. Only you can see them.</span>
              )}
            </div>
            <button type="button" className="link tan" disabled={busy} onClick={() => { setDraft(draftOf(saved)); setErrors({}); }}>
              Discard
            </button>
            <button type="button" className="btn go" disabled={busy} onClick={() => void save()}>
              Save changes
            </button>
          </div>
        </>
      )}

      {loading && (
        <Dialog title="Load these brandfiles?" className="load-brand" onClose={() => setLoading(null)}>
          <p className="dim">
            They replace the name, pictures and colours of this server for everyone. Save the current brandfiles first if you want
            to keep them.
          </p>
          <div className="need">
            <span className="th">
              {loading.logo ? <img src={loading.logo} alt="" /> : <img className="flag" src={flagIcon(colours)} alt="" />}
            </span>
            <div>
              <h3>{loading.name || branding.name}</h3>
              <span className="dim">{loading.file.name}</span>
            </div>
          </div>
          <div className="actions">
            <button type="button" className="link tan" onClick={() => setLoading(null)}>
              Cancel
            </button>
            <button type="button" className="btn go" disabled={busy} onClick={() => void load(loading.file)}>
              Load brandfiles
            </button>
          </div>
        </Dialog>
      )}
    </>
  );
}
