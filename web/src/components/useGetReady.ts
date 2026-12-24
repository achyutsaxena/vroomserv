import { errorMessage } from '../api/client.ts';
import { api } from '../api/index.ts';
import { useApp } from '../state/app.tsx';

export function useGetReady() {
  const { events, notify } = useApp();
  return async (eventId: number) => {
    try {
      await api.getReady(eventId);
      void events.reload();
    } catch (error) {
      notify(errorMessage(error), true);
    }
  };
}
