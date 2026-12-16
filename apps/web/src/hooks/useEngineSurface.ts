import { useQuery } from "@tanstack/react-query";
import { api } from "../lib/api";
import { setExperimentalEngines } from "../lib/engineAvailability";

interface EngineSurface {
  experimentalEngines: string[];
}

// Loads which dormant engines the server opted in and reveals only their UI.
// Fail closed: any error, missing data or end of session hides them again.
export function useEngineSurface(enabled = true) {
  const query = useQuery({
    queryKey: ["engine-surface"],
    queryFn: async () => {
      const { data } = await api.get<EngineSurface>("/system/engine-surface");
      return Array.isArray(data?.experimentalEngines)
        ? data.experimentalEngines.filter((e): e is string => typeof e === "string")
        : [];
    },
    enabled,
    staleTime: 5 * 60 * 1000,
    retry: false,
    refetchOnWindowFocus: false,
  });
  const engines = enabled && query.isSuccess && !query.isError ? query.data : undefined;
  // Derived from the query state on every render: idempotent (StrictMode double render/effects yield the same
  // value), never lags behind the query, and any error, disabled session or missing data hides the engines.
  setExperimentalEngines(engines ?? []);
  return query;
}
