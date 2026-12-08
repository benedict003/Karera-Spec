/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** Origin of the profile and lobby API, for example https://api.example.com */
  readonly VITE_API_URL?: string;
  /** Colyseus endpoint for phase 2 multiplayer. */
  readonly VITE_SERVER_URL?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
