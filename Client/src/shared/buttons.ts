// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

/*
  The buttons of the core modules: flat, the text as written, semibold, 8 px corners, at least 36 px
  high; the main action in the host's primary colour, the others outlined with a light neutral
  border. Class strings rather than CSS components, so they work the same standalone and inside the
  PluginHost.
*/
const btnBase =
  'inline-flex items-center justify-center gap-1.5 rounded-lg text-sm font-semibold transition-colors ' +
  'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-primary/40 focus-visible:ring-offset-1 ' +
  'disabled:cursor-not-allowed'
export const btn = {
  /** Main action of a section (send, import, report). */
  primary: `${btnBase} min-h-9 border border-primary bg-primary px-4 py-1.5 text-white hover:bg-primary/90 disabled:border-gray-300 disabled:bg-gray-200 disabled:text-gray-500`,
  /** Further actions (export, upload, status change). */
  secondary: `${btnBase} min-h-9 border border-[#D5DAE3] bg-white px-4 py-1.5 text-gray-900 hover:border-[#9AA3B2] hover:bg-[#F8F9FB] disabled:bg-gray-50 disabled:text-gray-400`,
  /** Small action inside a line (clear selection). */
  small: `${btnBase} border border-[#D5DAE3] bg-white px-2.5 py-1 text-xs text-gray-900 hover:border-[#9AA3B2] hover:bg-[#F8F9FB]`,
  /** Confirming a change that cannot be taken back (reject, withdraw). */
  danger: `${btnBase} min-h-9 border border-red-600 bg-red-600 px-4 py-1.5 text-white hover:bg-red-700 disabled:border-gray-300 disabled:bg-gray-200 disabled:text-gray-500`,
}

/** Colours per tone (Tone of maintenance.ts): fact cards, notices and steps share them. */
export const toneClass = {
  neutral: 'border-gray-200 bg-gray-50 text-gray-900',
  info: 'border-primary/20 bg-primary/5 text-primary',
  warning: 'border-amber-200 bg-amber-50 text-amber-900',
  danger: 'border-red-200 bg-red-50 text-red-800',
  success: 'border-emerald-200 bg-emerald-50 text-emerald-900',
} as const
