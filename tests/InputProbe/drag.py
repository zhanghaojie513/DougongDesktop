import gi,sys
gi.require_version('Gtk','3.0')
from gi.repository import Gtk,Gdk
from pathlib import Path
f=Path('sample file.txt').resolve().as_uri()
w=Gtk.Window(title='DGSource');w.set_default_size(120,100);w.move(0,0)
b=Gtk.Button(label='Drag')
b.drag_source_set(Gdk.ModifierType.BUTTON1_MASK,[],Gdk.DragAction.COPY)
b.drag_source_add_uri_targets()
b.connect('drag-data-get',lambda widget,ctx,data,info,t:data.set_uris([f]))
w.add(b);w.show_all();Gtk.main()
