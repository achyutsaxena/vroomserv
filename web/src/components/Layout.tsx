import { useEffect, useState } from 'react';
import { NavLink, Outlet, useLocation, useNavigate } from 'react-router';
import { useLook } from '../look.ts';
import { useApp } from '../state/app.tsx';
import { Dialog } from './Dialog.tsx';
import { Menu } from './Menu.tsx';
import { PasswordForm } from './PasswordForm.tsx';
import { Dot, Logo } from './ui.tsx';
import { useMediaQuery } from './useMediaQuery.ts';

export function Layout() {
  const { me, helper, reconnecting, notices, dismiss, notify, setMe, signOut } = useApp();
  const [password, setPassword] = useState(false);
  const { pathname } = useLocation();
  const navigate = useNavigate();
  const { name } = useLook();
  // The bottom bar is full on phones, so the helper page is in the menu there.
  const phone = useMediaQuery('(max-width: 759px)');

  // Braces matter: scrollTo returns a promise in new browsers, which React would take for a cleanup.
  useEffect(() => {
    window.scrollTo(0, 0);
  }, [pathname]);

  const paired = helper.data?.paired;
  const helperLabel = paired ? 'My Vroom Helper' : 'Share your cars';
  const tabs = [
    ['/', 'Race'],
    ['/events', 'Events'],
    ['/create', 'Create'],
    ['/downloads', 'Downloads'],
    ...(me.role === 'admin' ? [['/admin', 'Admin']] : []),
  ] as [string, string][];

  return (
    <>
      <a className="skip" href="#main">
        Skip to content
      </a>
      <header className="top">
        <NavLink to="/" className="brand" aria-label={`${name}, race`}>
          <Logo />
        </NavLink>
        <nav aria-label="Main">
          {tabs.map(([to, label]) => (
            <NavLink key={to} to={to} end={to === '/'}>
              {label}
            </NavLink>
          ))}
        </nav>
        {helper.data && (
          <NavLink to="/helper" className="my-helper wide-only">
            {paired && <Dot tone={helper.data.connected ? 'on' : 'off'} />}
            {helperLabel}
            {paired && <span className="sr-only">, {helper.data.connected ? 'connected' : 'not connected'}</span>}
          </NavLink>
        )}
        <Menu
          className="user"
          label={phone ? 'Menu' : me.username}
          items={[
            ...(phone ? [{ label: helperLabel, onSelect: () => navigate('/helper') }] : []),
            { label: 'Change password', onSelect: () => setPassword(true) },
            { label: 'Sign out', onSelect: () => void signOut() },
          ]}
        />
      </header>
      {reconnecting && (
        <p className="banner" role="status">
          <Dot tone="wait" />
          Reconnecting. What you see may be out of date.
        </p>
      )}
      <main id="main">
        <Outlet />
      </main>
      <div className="notices" aria-live="polite">
        {notices.map((n) => (
          <div key={n.id} className={n.error ? 'notice error' : 'notice'} role={n.error ? 'alert' : 'status'}>
            <span>{n.text}</span>
            <button type="button" className="link" onClick={() => dismiss(n.id)}>
              Close
            </button>
          </div>
        ))}
      </div>
      {password && (
        <Dialog title="Change password" onClose={() => setPassword(false)}>
          <PasswordForm
            currentLabel="Current password"
            submitLabel="Change password"
            onDone={(updated) => {
              setMe(updated);
              setPassword(false);
              notify('Password changed.');
            }}
          />
          <button type="button" className="link" onClick={() => setPassword(false)}>
            Cancel
          </button>
        </Dialog>
      )}
    </>
  );
}
