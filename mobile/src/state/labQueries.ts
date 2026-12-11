import { useQuery } from '@tanstack/react-query';
import { useSession } from './session';

/** Catalogue for the selected lab. Persisted, so item lookup works offline. */
export function useItems() {
  const { api, lab } = useSession();
  return useQuery({
    queryKey: ['items', lab?.id],
    queryFn: () => api.items(lab!.id),
    enabled: !!lab,
  });
}

export function useCourses() {
  const { api, lab } = useSession();
  return useQuery({
    queryKey: ['courses', lab?.id],
    queryFn: () => api.courses(lab!.id),
    enabled: !!lab,
  });
}

/** Unit codes that allow fractional quantities (metres, grams...). */
export function useFractionUnits(): ReadonlySet<string> {
  const { api } = useSession();
  const query = useQuery({ queryKey: ['units'], queryFn: api.units, staleTime: 24 * 60 * 60 * 1000 });
  return new Set((query.data ?? []).filter((unit) => unit.allowsFraction).map((unit) => unit.code));
}
