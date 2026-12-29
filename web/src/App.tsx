import { useCallback, useEffect, useState } from 'react';
import { createBrowserRouter, Navigate } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { ApiError, errorMessage, onApiError } from './api/client.ts';
import { api } from './api/index.ts';
import type { Me } from './api/types.ts';
import { Layout } from './components/Layout.tsx';
import { LoadError, Loading } from './components/ui.tsx';
import { Admin } from './pages/Admin.tsx';
import { Create } from './pages/create/Create.tsx';
import { Downloads } from './pages/Downloads.tsx';
import { Events } from './pages/Events.tsx';
import { Helper } from './pages/Helper.tsx';
import { Race } from './pages/Race.tsx';
import { ForcedPassword, SignIn } from './pages/SignIn.tsx';
import { AppProvider, useApp } from './state/app.tsx';

function AdminOnly() {
  return useApp().me.role === 'admin' ? <Admin /> : <Navigate to="/" replace />;
}

const router = createBrowserRouter([
  {
    element: <Layout />,
    children: [
      { path: '/', element: <Race /> },
      { path: '/events', element: <Events /> },
      { path: '/create', element: <Create key="new" /> },
      { path: '/create/:id', element: <Create key="edit" /> },
      { path: '/downloads', element: <Downloads /> },
      { path: '/helper', element: <Helper /> },
      { path: '/helper/connect', element: <Helper another /> },
      { path: '/admin', element: <AdminOnly /> },
      { path: '*', element: <Navigate to="/" replace /> },
    ],
  },
]);

export function App() {
  // undefined while checking, null when signed out.
  const [me, setMe] = useState<Me | null>();
  const [error, setError] = useState('');

  const check = useCallback(async () => {
    setError('');
    try {
      setMe(await api.me());
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) setMe(null);
      else setError(errorMessage(e));
    }
  }, []);

  useEffect(() => void check(), [check]);

  useEffect(
    () =>
      onApiError((e) => {
        if (e.status === 401) setMe(null);
        if (e.code === 'mustChangePassword') setMe((m) => (m ? { ...m, mustChangePassword: true } : m));
      }),
    [],
  );

  const signOut = useCallback(async () => {
    try {
      await api.logout();
    } catch {
      // Signed out on this device either way.
    }
    setMe(null);
  }, []);

  if (error) return <LoadError message={error} retry={() => void check()} />;
  if (me === undefined) return <Loading what="vroomserv" />;
  if (me === null) return <SignIn onSignedIn={setMe} />;
  if (me.mustChangePassword) return <ForcedPassword onDone={setMe} onSignOut={() => void signOut()} />;
  return (
    <AppProvider key={me.id} me={me} setMe={setMe} signOut={signOut}>
      <RouterProvider router={router} />
    </AppProvider>
  );
}
