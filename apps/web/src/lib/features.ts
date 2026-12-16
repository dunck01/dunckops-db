// Build-time UI gate only; API authorization remains mandatory.
// Multi-server management (SSH) is released as a preview; set VITE_EXPERIMENTAL_SERVER_ONBOARDING=false to hide it.
export const experimentalServerOnboardingEnabled = import.meta.env.VITE_EXPERIMENTAL_SERVER_ONBOARDING !== 'false';
