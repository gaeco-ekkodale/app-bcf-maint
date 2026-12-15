// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { ReactNode, useContext, useState } from 'react'
import { AuthContext } from 'react-oidc-context'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { setAccessToken } from '../api/client'
import ProgressSnackbar from '../features/progress/ProgressSnackbar'
import { GERMAN_PROGRESS_TEXTS } from '../features/progress/progressBoard'

/**
 * What the exposed module needs around it: a query cache, the user's access token for the API and
 * the snackbar for the notices (`notify`).
 *
 * The host (PluginHost) renders each plugin inside its own react-oidc-context AuthProvider, with a
 * token exchanged for that plugin's Keycloak client (POST plugins/{clientId}/token, done by the
 * host). The context is read directly instead of via useAuth(), which throws without a provider -
 * StandaloneApp runs without one when no Keycloak is configured.
 */
export function PluginShell({ children }: { children: ReactNode }) {
  // Created once: the OIDC context changes on sign-in and on every silent renew.
  const [queryClient] = useState(
    () => new QueryClient({ defaultOptions: { queries: { staleTime: 30_000, retry: 1 } } }),
  )
  const auth = useContext(AuthContext)

  // Set during render, not in an effect: the first queries of the children start in the same
  // commit and must already carry the token.
  setAccessToken(auth?.user?.access_token)

  return (
    <QueryClientProvider client={queryClient}>
      <ProgressSnackbar texts={GERMAN_PROGRESS_TEXTS} locale="de-DE" />
      <div className="flex h-full min-h-full w-full flex-1 flex-col overflow-hidden bg-light text-gray-900">{children}</div>
    </QueryClientProvider>
  )
}
