---
description: Explains the receiving desk procedure before stock is posted.
aliases: [goods-in]
projects: [LedgerKit]
symbols:
  - T:LedgerKit.Journal
---
# Dock handover

The receiving desk checks each parcel at the dock.

## Record a receipt

Record the shipment tracking receipt with `Journal.Append` before posting stock.
Mark the dock slip with the receiving clerk's initials.

## Seal the log

Wait for the durable checkpoint before handing the manifest to the next shift.
