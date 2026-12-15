// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { ApiError } from '../api/client'
import type { NodeContext, Topic, TopicEvent } from '../api/bcf'

// German names of the classes a maintenance request is typically about (IFC without the prefix).
const IFC_NAMES: Record<string, string> = {
  Actuator: 'Aktor',
  AirTerminal: 'Luftauslass',
  Alarm: 'Melder',
  Beam: 'Träger',
  Boiler: 'Kessel',
  Building: 'Gebäude',
  BuildingElementProxy: 'Sonstiges Bauteil',
  BuildingStorey: 'Geschoss',
  CableSegment: 'Kabel',
  Chiller: 'Kältemaschine',
  Chimney: 'Schornstein',
  Column: 'Stütze',
  CommunicationsAppliance: 'Kommunikationsgerät',
  Controller: 'Regler',
  CoolingTower: 'Kühlturm',
  Covering: 'Bekleidung',
  CurtainWall: 'Vorhangfassade',
  Damper: 'Klappe',
  DistributionBoard: 'Verteiler',
  DistributionSystem: 'Anlage',
  Door: 'Tür',
  DuctSegment: 'Luftkanal',
  ElectricAppliance: 'Elektrogerät',
  ElectricDistributionBoard: 'Verteiler',
  Fan: 'Ventilator',
  Filter: 'Filter',
  FireSuppressionTerminal: 'Löschanlage',
  FlowMeter: 'Zähler',
  Footing: 'Fundament',
  FurnishingElement: 'Einrichtung',
  Furniture: 'Möbel',
  Lamp: 'Lampe',
  LightFixture: 'Leuchte',
  Member: 'Stab',
  Outlet: 'Steckdose',
  Pile: 'Pfahl',
  PipeSegment: 'Rohr',
  Plate: 'Platte',
  Pump: 'Pumpe',
  Railing: 'Geländer',
  Ramp: 'Rampe',
  Roof: 'Dach',
  SanitaryTerminal: 'Sanitärobjekt',
  Sensor: 'Sensor',
  ShadingDevice: 'Sonnenschutz',
  Site: 'Grundstück',
  Slab: 'Decke',
  Space: 'Raum',
  SpaceHeater: 'Heizkörper',
  Stair: 'Treppe',
  StairFlight: 'Treppenlauf',
  SwitchingDevice: 'Schalter',
  System: 'Anlage',
  Tank: 'Behälter',
  TransportElement: 'Aufzug',
  UnitaryEquipment: 'Klimagerät',
  Valve: 'Ventil',
  Wall: 'Wand',
  WallStandardCase: 'Wand',
  Window: 'Fenster',
}

/** Last segment of a classification IRI: ".../ifc/4.3/class/IfcDoor" -> "IfcDoor", "...#Pump" -> "Pump". */
export function classLabel(classification: string | null | undefined): string {
  const trimmed = (classification ?? '').trim().replace(/[/#]+$/, '')
  return trimmed.split(/[/#]/).pop() ?? trimmed
}

/** German class name for people: "IfcDoor" -> "Tür", the IBPDI building -> "Gebäude"; else the class without "Ifc". */
export function className(classification: string | null | undefined): string {
  const label = classLabel(classification)
  if (label === 'Building') return 'Gebäude'
  // IFC class names are short; the length cap keeps the suffix regex below linear in practice.
  if (label.startsWith('Ifc') && label.length <= 80) {
    const base = label.slice(3)
    // Predefined types carry their enum value as upper-case suffix: IfcDoorGATE -> Door.
    const name = IFC_NAMES[base] ?? IFC_NAMES[base.replace(/[A-Z_]{2,}$/, '')]
    if (name) return name
  }
  return label.replace(/^Ifc/, '')
}

/**
 * Readable element name. Authoring tools export "Family:Type:ElementId", e.g.
 * "TU DF 1 - Haustüre:DL - 900 x 2175:2449829" -> "TU DF 1 - Haustüre · DL - 900 x 2175":
 * the numeric id goes, a type named like its family is shown once.
 */
export function elementName(name: string | null | undefined): string {
  if (!name) return ''
  const parts = name.split(':').map((p) => p.trim()).filter(Boolean)
  if (parts.length > 1 && /^\d+$/.test(parts[parts.length - 1])) parts.pop()
  const unique = parts.filter((p, i) => i === 0 || p !== parts[i - 1])
  return unique.join(' · ') || name
}

/** How a building object is called on screen: its readable name, else its German class name. */
export function objectName(node: Pick<NodeContext, 'name' | 'classification'> | null | undefined): string {
  if (!node) return 'das Gebäude'
  return elementName(node.name) || className(node.classification) || 'Objekt'
}

/** The graph node a request was reported on: the reference link urn:gaeco:node:{id} of reports from gaeco. */
export function nodeIdOf(topic: Pick<Topic, 'reference_links'>): string | undefined {
  for (const link of topic.reference_links ?? []) {
    const match = /^urn:gaeco:node:([0-9a-f-]{36})$/i.exec(link.trim())
    if (match) return match[1]
  }
  return undefined
}

const FIELDS: Record<string, string> = {
  assigned_to: 'Zuständig',
  description: 'Beschreibung',
  due_date: 'Fällig am',
  label: 'Gewerk',
  priority: 'Priorität',
  stage: 'Phase',
  status: 'Status',
  title: 'Titel',
  type: 'Anfrageart',
}

/** One entry of the request history in German (BCF event actions: status_updated, label_added, ...). */
export function eventText(event: Pick<TopicEvent, 'actions'>): string {
  const types = event.actions.map((a) => a.type)
  if (types.includes('topic_created')) return 'Anfrage angelegt'
  if (types.includes('comment_created')) return 'Kommentar geschrieben'
  const texts = event.actions.map(({ type, value }) => {
    if (type.startsWith('viewpoint_')) return 'Ansicht geändert'
    if (type === 'comment_text_updated') return 'Kommentar geändert'
    if (type === 'description_updated') return 'Beschreibung geändert'
    const match = /^(.+)_(updated|added|removed)$/.exec(type)
    const field = match ? (FIELDS[match[1]] ?? match[1]) : type
    if (match?.[2] === 'removed') return `${field} entfernt${value ? `: ${value}` : ''}`
    return value ? `${field}: ${value}` : `${field} geändert`
  })
  return [...new Set(texts)].join(' · ')
}

/** German result of a topic in the BCF-XML import report. */
export function importResultText(result: string): string {
  return { imported: 'importiert', skipped: 'übersprungen (schon vorhanden)', rejected: 'abgelehnt' }[result] ?? result
}

/**
 * What a failed call means for the user, in German; the service's own message (English, with rule
 * numbers) goes to the technical details.
 */
export function friendlyError(error: unknown): { title: string; detail?: string } {
  if (error instanceof ApiError) {
    const detail = `HTTP ${error.status}: ${error.message}`
    if (/proof document/i.test(error.message)) return { title: 'Erst einen Nachweis hochladen, dann als durchgeführt melden.', detail }
    if (/requires (a prior|an accepted)/i.test(error.message)) return { title: 'Die Anfrage muss zuerst angenommen werden.', detail }
    if (/can only be closed|is (geschlossen|closed)/i.test(error.message)) return { title: 'Die Anfrage ist schon abgeschlossen.', detail }
    if (error.status === 401) return { title: 'Die Anmeldung ist abgelaufen. Bitte die Seite neu laden.', detail }
    if (error.status === 403) return { title: 'Dafür fehlt Ihrer Rolle die Berechtigung.', detail }
    if (error.status === 404) return { title: 'Nicht gefunden – vielleicht wurde es inzwischen geändert.', detail }
    if (error.status === 409) return { title: 'Das wurde inzwischen geändert. Bitte neu laden.', detail }
    if (error.status >= 500) return { title: 'bcfMaint ist gerade nicht erreichbar. Bitte gleich noch einmal versuchen.', detail }
    return { title: 'Die Eingabe wurde nicht angenommen.', detail }
  }
  // fetch rejects with a TypeError when the service cannot be reached at all.
  if (error instanceof TypeError) return { title: 'Keine Verbindung zu bcfMaint. Bitte gleich noch einmal versuchen.', detail: error.message }
  return { title: 'Etwas ist schiefgegangen.', detail: error instanceof Error ? error.message : String(error) }
}
